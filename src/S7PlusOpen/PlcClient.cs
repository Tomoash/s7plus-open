// s7plus-open - read-only S7CommPlus client. LGPL-3.0-or-later, see LICENSE.
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using S7CommPlusDriver;
using S7CommPlusDriver.Alarming;
using S7CommPlusDriver.ClientApi;

namespace S7PlusOpen
{
    /// <summary>
    /// Read-only connection to an S7-1500 / S7-1200 CPU over S7CommPlus with TLS (ISO-on-TCP, port 102).
    /// The certificate of the CPU must be pinned: read it with <see cref="GetCertificate"/>, check it against
    /// TIA Portal once, then pass its SHA-256 to <see cref="Connect"/>. This version only reads; it has no
    /// write, RUN/STOP or download functions. Not thread safe for parallel calls; calls are serialized.
    /// </summary>
    public sealed class PlcClient : IDisposable
    {
        // object and attribute ids (see Core/Ids.cs of the driver; the cycle and state attributes were
        // identified on an S7-1500 FW V4.0)
        public const uint CpuExecUnit = 52;
        public const uint AttrOperatingState = 2168;
        public static readonly uint[] AttrCycle = { 2171, 2172, 2173, 2174, 2175 };
        public const uint AttrName = 233;
        public const uint AttrBlockNumber = 2521;
        public const uint AttrStandardAccess = 2522;
        public const uint AttrLanguage = 2523;
        public const uint AttrCodeChanged = 2529;
        public const uint AttrInterfaceChanged = 2543;
        /// <summary>Upper 16 bits of the relation id of the block types.</summary>
        public static readonly Dictionary<string, uint> BlockAreas = new Dictionary<string, uint>
        {
            { "DB", 0x8A0E }, { "FB", 0x8A12 }, { "FC", 0x8A13 }, { "OB", 0x8A32 },
        };

        /// <summary>Folder searched first for libssl-3 / libcrypto-3 (.NET 8 only; default: S7PLUS_OPENSSL_DIR).</summary>
        public static string OpenSslDirectory
        {
            get { return OpenSsl.Resolver.Directory; }
            set { OpenSsl.Resolver.Directory = value; }
        }

        /// <summary>Items per read request.</summary>
        public int BatchSize = 50;
        public string Host { get; }
        public int Port { get; }
        public int TimeoutMs { get; }
        public bool Connected { get { return _conn != null; } }

        private S7CommPlusConnection _conn;
        private Dictionary<string, VarInfo> _vars;
        private readonly object _lock = new object();
        private static readonly Regex s_access = new Regex("^[0-9A-Fa-f]+(\\.[0-9A-Fa-f]+)+$");

        public PlcClient(string host, int port = 102, int timeoutMs = 5000)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("host is empty", nameof(host));
            Host = host.Trim();
            Port = port <= 0 ? 102 : port;
            TimeoutMs = timeoutMs <= 0 ? 5000 : timeoutMs;
        }

        // ------------------------------------------------------------------------------------------ connection
        /// <summary>TLS handshake only: returns the certificate of the CPU. Nothing else is sent.</summary>
        public static CertificateInfo GetCertificate(string host, int port = 102, int timeoutMs = 5000)
        {
            var c = new S7CommPlusConnection { Port = port <= 0 ? 102 : port, HandshakeOnly = true };
            int res = c.Connect(host, "", "", timeoutMs <= 0 ? 5000 : timeoutMs);
            if (res != 0) throw Error(res, c.ConnectStep);
            if (c.PeerCertificateDer == null) throw Error(S7Consts.errTlsNoPeerCertificate, c.ConnectStep);
            return Describe(c.PeerCertificateDer);
        }

        public static CertificateInfo Describe(byte[] der)
        {
            var info = new CertificateInfo { Der = der, Sha256 = FormatFingerprint(Sha256(der)) };
            try
            {
                var x = new X509Certificate2(der);
                info.Subject = x.Subject;
                info.Issuer = x.Issuer;
                info.NotBefore = x.NotBefore.ToUniversalTime();
                info.NotAfter = x.NotAfter.ToUniversalTime();
                info.SelfSigned = x.Subject == x.Issuer;
            }
            catch (CryptographicException)
            {
                // fingerprint is still valid; the rest stays empty
            }
            return info;
        }

        /// <summary>
        /// Connects with the pinned certificate (SHA-256, any format: "AA:BB:..", "aabb.."). The connection is
        /// closed before the session is set up - and before a password is used - when the CPU presents another
        /// certificate. password / user: only when the CPU protection asks for them (access level).
        /// </summary>
        public void Connect(string certificateSha256, string password = null, string user = null)
        {
            if (string.IsNullOrEmpty(S7CommPlusConnection.NormalizeFingerprint(certificateSha256)))
                throw new S7PlusException("The certificate fingerprint is missing. Read it with GetCertificate, check it in TIA Portal and pass it to Connect.");
            lock (_lock)
            {
                Close();
                var c = new S7CommPlusConnection { Port = Port, PinnedCertificateSha256 = certificateSha256 };
                int res = c.Connect(Host, password ?? "", user ?? "", TimeoutMs);
                if (res != 0)
                {
                    try { c.Disconnect(); } catch (Exception) { /* connection already closed by the error */ }
                    throw Error(res, c.ConnectStep);
                }
                _conn = c;
            }
        }

        public void Close()
        {
            lock (_lock)
            {
                if (_conn == null) return;
                try { _conn.Disconnect(); }
                catch (Exception) { /* the CPU may have closed the connection already */ }
                _conn = null;
                _vars = null;
            }
        }

        public void Dispose() { Close(); }

        // ------------------------------------------------------------------------------------------ CPU
        public CpuState GetCpuState()
        {
            var a = ReadAttributes(CpuExecUnit, new[] { AttrOperatingState })[0];
            if (!a.Ok || !(a.Value is int raw)) return new CpuState { Mode = "unknown", Raw = -1 };
            switch (raw)
            {
                case 3: return new CpuState { Mode = "run", Raw = raw, Verified = true };
                case 1: return new CpuState { Mode = "stop", Raw = raw, Verified = false };
                default: return new CpuState { Mode = "unknown", Raw = raw };
            }
        }

        public CycleTimes GetCycleTimes()
        {
            var r = ReadAttributes(CpuExecUnit, AttrCycle);
            double Ms(int i) { return r[i].Ok && r[i].Value is long ns ? ns / 1e6 : double.NaN; }
            return new CycleTimes
            {
                ConfiguredMaxMs = Ms(0), ConfiguredMinMs = Ms(1), MeasuredMaxMs = Ms(2), MeasuredMinMs = Ms(3), LastMs = Ms(4),
            };
        }

        /// <summary>Reads attributes of one object of the CPU (relation id, attribute ids).</summary>
        public List<AttributeValue> ReadAttributes(uint rid, IList<uint> attributeIds)
        {
            var pairs = new List<KeyValuePair<uint, uint>>();
            foreach (uint a in attributeIds) pairs.Add(new KeyValuePair<uint, uint>(rid, a));
            var raw = ReadPairs(pairs);
            var list = new List<AttributeValue>();
            for (int i = 0; i < pairs.Count; i++)
            {
                list.Add(new AttributeValue
                {
                    Id = pairs[i].Value, Ok = raw[i].Error == 0 && raw[i].Value != null, ErrorCode = raw[i].Error,
                    TypeName = Values.TypeName(raw[i].Value), Value = Values.ToPlain(raw[i].Value),
                    Text = raw[i].Value == null ? null : raw[i].Value.ToString(),
                });
            }
            return list;
        }

        // ------------------------------------------------------------------------------------------ blocks
        /// <summary>
        /// DB (complete list from the CPU) and FB / FC / OB (found by number up to maxNumber / maxObNumber),
        /// with name, language code and the times of the last change of code and interface.
        /// </summary>
        public List<BlockInfo> GetBlocks(int maxNumber = 9999, int maxObNumber = 999)
        {
            var rids = new List<KeyValuePair<string, uint>>();
            lock (_lock)
            {
                var conn = Conn();
                int res = conn.GetListOfDatablocks(out List<S7CommPlusConnection.DatablockInfo> dbs);
                if (res != 0) throw Error(res, null);
                foreach (var d in dbs) rids.Add(new KeyValuePair<string, uint>("DB", d.db_block_relid));
            }
            foreach (string kind in new[] { "FB", "FC", "OB" })
            {
                int max = kind == "OB" ? maxObNumber : maxNumber;
                var probe = new List<KeyValuePair<uint, uint>>();
                for (int n = 1; n <= max; n++) probe.Add(new KeyValuePair<uint, uint>((BlockAreas[kind] << 16) | (uint)n, AttrName));
                var found = ReadPairs(probe);
                for (int i = 0; i < probe.Count; i++)
                {
                    if (found[i].Error == 0 && found[i].Value != null) rids.Add(new KeyValuePair<string, uint>(kind, probe[i].Key));
                }
            }
            uint[] detail = { AttrName, AttrBlockNumber, AttrLanguage, AttrCodeChanged, AttrInterfaceChanged, AttrStandardAccess };
            var pairs = new List<KeyValuePair<uint, uint>>();
            foreach (var r in rids) foreach (uint a in detail) pairs.Add(new KeyValuePair<uint, uint>(r.Value, a));
            var vals = ReadPairs(pairs);
            var blocks = new List<BlockInfo>();
            for (int i = 0; i < rids.Count; i++)
            {
                object V(int k) { var x = vals[i * detail.Length + k]; return x.Error == 0 ? Values.ToPlain(x.Value) : null; }
                uint rid = rids[i].Value;
                blocks.Add(new BlockInfo
                {
                    Type = rids[i].Key, Rid = rid,
                    Name = V(0) as string ?? "",
                    Number = V(1) is ushort num ? num : (int)(rid & 0xFFFF),
                    LanguageCode = V(2) is ushort lang ? lang : -1,
                    CodeChanged = Values.FromUnixNs(V(3)),
                    InterfaceChanged = Values.FromUnixNs(V(4)),
                    StandardAccess = rids[i].Key == "DB" && V(5) is bool std ? std : (bool?)null,
                });
            }
            blocks.Sort((a, b) =>
            {
                int t = Order(a.Type).CompareTo(Order(b.Type));
                return t != 0 ? t : a.Number.CompareTo(b.Number);
            });
            return blocks;
        }

        private static int Order(string t) { return t == "DB" ? 0 : t == "FB" ? 1 : t == "FC" ? 2 : 3; }

        /// <summary>Comments of the variables (XML, per language) and of the block. rid e.g. 0x8A0E0000 + DB number.</summary>
        public Comments GetComments(uint rid)
        {
            lock (_lock)
            {
                int res = Conn().GetCommentsXml(rid, out string lines, out string block);
                if (res != 0) throw Error(res, null);
                return new Comments { Rid = rid, LineCommentsXml = lines, BlockCommentXml = block };
            }
        }

        // ------------------------------------------------------------------------------------------ variables
        /// <summary>All variables the CPU offers by name (DBs, I, Q, M, timers, counters).</summary>
        public List<Variable> Browse()
        {
            var list = new List<Variable>();
            foreach (var v in BrowseRaw().Values)
            {
                list.Add(new Variable
                {
                    Name = v.Name, Access = v.AccessSequence, Softdatatype = v.Softdatatype,
                    TypeName = Values.SoftdatatypeName(v.Softdatatype), OptimizedOffset = v.OptAddress,
                    StandardOffset = v.NonOptAddress, StandardBit = v.NonOptBitoffset,
                });
            }
            return list;
        }

        private Dictionary<string, VarInfo> BrowseRaw()
        {
            lock (_lock)
            {
                if (_vars != null) return _vars;
                int res = Conn().Browse(out List<VarInfo> vars);
                if (res != 0) throw Error(res, null);
                var map = new Dictionary<string, VarInfo>(vars.Count, StringComparer.Ordinal);
                foreach (var v in vars) map[v.Name] = v;
                _vars = map;
                return map;
            }
        }

        /// <summary>
        /// Reads variables by symbolic name (as returned by Browse, e.g. "MyDb.Member", "IArea.Start") or by
        /// access sequence ("8A0E0001.A"). Works for optimized and standard DBs.
        /// </summary>
        public List<ReadResult> Read(IEnumerable<string> names)
        {
            var items = new List<string>(names);
            var vars = BrowseRaw();
            var results = new ReadResult[items.Count];
            var pending = new List<int>();
            var addresses = new List<ItemAddress>();
            var infos = new List<VarInfo>();
            for (int i = 0; i < items.Count; i++)
            {
                string n = items[i] ?? "";
                if (vars.TryGetValue(n, out VarInfo vi))
                {
                    pending.Add(i); infos.Add(vi); addresses.Add(new ItemAddress(vi.AccessSequence));
                }
                else if (s_access.IsMatch(n))
                {
                    pending.Add(i); infos.Add(null); addresses.Add(new ItemAddress(n));
                }
                else
                {
                    results[i] = new ReadResult { Name = n, Ok = false, Error = "unknown name" };
                }
            }
            var raw = ReadAddresses(addresses);
            for (int k = 0; k < pending.Count; k++)
            {
                int i = pending[k];
                var r = new ReadResult { Name = items[i], ErrorCode = raw[k].Error, Ok = raw[k].Error == 0 && raw[k].Value != null };
                if (r.Ok)
                {
                    r.TypeName = infos[k] != null ? Values.SoftdatatypeName(infos[k].Softdatatype) : Values.TypeName(raw[k].Value);
                    r.Value = Values.ToPlain(raw[k].Value);
                    r.Text = Format(items[i], addresses[k], infos[k], raw[k]);
                }
                else
                {
                    r.Error = raw[k].Value == null && raw[k].Error == 0 ? "no value" : "error 0x" + raw[k].Error.ToString("X");
                }
                results[i] = r;
            }
            return new List<ReadResult>(results);
        }

        private static string Format(string name, ItemAddress address, VarInfo info, Raw raw)
        {
            if (info != null)
            {
                try
                {
                    var tag = PlcTags.TagFactory(name, address, info.Softdatatype);
                    if (tag != null)
                    {
                        tag.ProcessReadResult(raw.Value, raw.Error);
                        if (tag.Quality == PlcTagQC.TAG_QUALITY_GOOD)
                        {
                            string s = tag.ToString();
                            int p = s.IndexOf(": ", StringComparison.Ordinal);
                            return p >= 0 ? s.Substring(p + 2) : s;
                        }
                    }
                }
                catch (Exception)
                {
                    // types the driver cannot format: fall back to the raw value
                }
            }
            object plain = Values.ToPlain(raw.Value);
            if (plain is Array arr)
            {
                var sb = new StringBuilder("[");
                for (int i = 0; i < arr.Length; i++) sb.Append(i == 0 ? "" : ", ").Append(arr.GetValue(i));
                return sb.Append(']').ToString();
            }
            return plain != null ? Convert.ToString(plain, System.Globalization.CultureInfo.InvariantCulture) : raw.Value.ToString();
        }

        // ------------------------------------------------------------------------------------------ alarms
        /// <summary>Active alarms (program alarms, system diagnostics) with texts in the given language (LCID, e.g. 1033 = en-US).</summary>
        public List<Alarm> GetActiveAlarms(int languageId = 1033)
        {
            List<AlarmsDai> dais;
            lock (_lock)
            {
                int res = Conn().GetActiveAlarms(out dais, languageId);
                if (res != 0) throw Error(res, null);
            }
            var list = new List<Alarm>();
            foreach (var d in dais)
            {
                var a = new Alarm
                {
                    CpuAlarmId = d.CpuAlarmId, AlarmDomain = d.AlarmDomain, MessageType = d.MessageType,
                    AllStatesInfo = d.AllStatesInfo, SequenceCounter = d.SequenceCounter,
                };
                if (d.HmiInfo != null) { a.Priority = d.HmiInfo.Priority; a.AlarmClass = d.HmiInfo.AlarmClass; }
                if (d.AsCgs != null)
                {
                    a.State = d.AsCgs.SubtypeId == 2677 ? "going" : d.AsCgs.SubtypeId == 2673 ? "coming" : null;
                    a.Timestamp = Time(d.AsCgs.Timestamp);
                    a.AckTimestamp = Time(d.AsCgs.AckTimestamp);
                    var av = d.AsCgs.AssociatedValues;
                    if (av != null)
                    {
                        foreach (var sd in new[] { av.SD_1, av.SD_2, av.SD_3, av.SD_4, av.SD_5, av.SD_6, av.SD_7, av.SD_8, av.SD_9, av.SD_10 })
                        {
                            if (sd != null) a.AssociatedValues.Add(sd.ToString());
                        }
                    }
                }
                var t = d.AlarmTexts;
                if (t != null)
                {
                    a.LanguageId = t.LanguageId;
                    a.Text = t.AlarmText;
                    a.Infotext = t.Infotext;
                    foreach (string s in new[] { t.AdditionalText1, t.AdditionalText2, t.AdditionalText3, t.AdditionalText4, t.AdditionalText5,
                                                 t.AdditionalText6, t.AdditionalText7, t.AdditionalText8, t.AdditionalText9 })
                    {
                        a.AdditionalTexts.Add(s ?? "");
                    }
                    while (a.AdditionalTexts.Count > 0 && a.AdditionalTexts[a.AdditionalTexts.Count - 1] == "")
                        a.AdditionalTexts.RemoveAt(a.AdditionalTexts.Count - 1);
                }
                list.Add(a);
            }
            return list;
        }

        private static DateTime? Time(DateTime t)
        {
            return t.Year < 1980 ? (DateTime?)null : t;
        }

        // ------------------------------------------------------------------------------------------ helpers
        private struct Raw
        {
            public object Value;
            public ulong Error;
        }

        private S7CommPlusConnection Conn()
        {
            if (_conn == null) throw new S7PlusException("Not connected.");
            return _conn;
        }

        private List<Raw> ReadPairs(List<KeyValuePair<uint, uint>> pairs)
        {
            var addresses = new List<ItemAddress>(pairs.Count);
            foreach (var p in pairs) addresses.Add(new ItemAddress(p.Key, p.Value));
            return ReadAddresses(addresses);
        }

        private List<Raw> ReadAddresses(List<ItemAddress> addresses)
        {
            var result = new List<Raw>(addresses.Count);
            lock (_lock)
            {
                var conn = Conn();
                int batch = Math.Max(1, BatchSize);
                for (int i = 0; i < addresses.Count; i += batch)
                {
                    var chunk = addresses.GetRange(i, Math.Min(batch, addresses.Count - i));
                    int res = conn.ReadValues(chunk, out List<object> values, out List<ulong> errors);
                    if (res != 0) throw Error(res, null);
                    for (int k = 0; k < chunk.Count; k++)
                    {
                        result.Add(new Raw
                        {
                            Value = values != null && k < values.Count ? values[k] : null,
                            Error = errors != null && k < errors.Count ? errors[k] : 0,
                        });
                    }
                }
            }
            return result;
        }

        private static byte[] Sha256(byte[] data)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(data);
        }

        public static string FormatFingerprint(byte[] hash)
        {
            return BitConverter.ToString(hash).Replace('-', ':');
        }

        // ------------------------------------------------------------------------------------------ errors
        public static readonly Dictionary<string, string> Steps = new Dictionary<string, string>
        {
            { "tcp", "TCP / ISO-on-TCP connection" }, { "initssl", "InitSSL request" }, { "tls", "TLS handshake" },
            { "session", "session setup" }, { "legitimation", "login (access level)" }, { "connected", "connected" },
        };

        public static string ErrorText(int code)
        {
            switch (code)
            {
                case S7Consts.errTCPConnectionTimeout: return "Connection timed out - the CPU does not answer on port 102.";
                case S7Consts.errTCPConnectionFailed: return "The TCP / ISO-on-TCP connection could not be established.";
                case S7Consts.errTCPReceiveTimeout:
                case S7Consts.errTCPDataReceive: return "The CPU did not answer in time.";
                case S7Consts.errTCPConnectionReset: return "The CPU closed the connection.";
                case S7Consts.errTCPNotConnected: return "Not connected.";
                case S7Consts.errTCPUnreachableHost: return "The CPU is not reachable in the network.";
                case S7Consts.errIsoConnect: return "The CPU refused the ISO-on-TCP connection.";
                case S7Consts.errIsoInvalidPDU: return "Invalid answer - the CPU probably does not support secure communication (TLS, S7-1500 FW >= 2.9 / S7-1200 FW >= 4.5).";
                case S7Consts.errOpenSSL: return "OpenSSL 3 could not be loaded (libssl-3 / libcrypto-3). Set S7PLUS_OPENSSL_DIR to its folder.";
                case S7Consts.errTlsNoPeerCertificate: return "The CPU did not present a certificate in the TLS handshake.";
                case S7Consts.errTlsCertificateMismatch: return "The certificate of the CPU does not match the pinned fingerprint - the connection was closed, no password was used.";
                case S7Consts.errCliNeedPassword: return "The CPU protection requires a password.";
                case S7Consts.errCliInvalidPassword: return "Wrong password.";
                case S7Consts.errCliAccessDenied: return "Access denied by the CPU protection.";
                default: return "S7CommPlus error 0x" + code.ToString("X8") + ".";
            }
        }

        private static S7PlusException Error(int code, string step)
        {
            string msg = ErrorText(code);
            if (!string.IsNullOrEmpty(step) && Steps.TryGetValue(step, out string s) && step != "connected") msg += " (step: " + s + ")";
            return new S7PlusException(msg, code, step);
        }
    }
}
