// s7plus-open native library: C ABI over S7PlusOpen.PlcClient. LGPL-3.0-or-later, see LICENSE.
// Every function that returns char* returns a UTF-8 JSON document allocated by the library; free it with
// s7p_free. Success: {"ok":true,"result":...}; failure: {"ok":false,"error":"...","code":n,"step":"..."}.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace S7PlusOpen.Native
{
    public static unsafe class Exports
    {
        private static readonly ConcurrentDictionary<long, PlcClient> s_clients = new ConcurrentDictionary<long, PlcClient>();
        private static long s_next;
        private static readonly TextWriter s_stdout = Console.Out;

        static Exports()
        {
            // the driver writes diagnostics to stdout; keep the host's stdout clean unless asked for
            if (Environment.GetEnvironmentVariable("S7PLUS_DEBUG") != "1") Console.SetOut(TextWriter.Null);
        }

        // ------------------------------------------------------------------------------------------ memory, settings
        [UnmanagedCallersOnly(EntryPoint = "s7p_free")]
        public static void Free(byte* p)
        {
            if (p != null) NativeMemory.Free(p);
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_version")]
        public static byte* Version()
        {
            return Run(w => w.WriteStringValue(typeof(PlcClient).Assembly.GetName().Version.ToString(3)));
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_set_openssl_dir")]
        public static void SetOpenSslDir(byte* dir)
        {
            PlcClient.OpenSslDirectory = Str(dir);
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_set_debug")]
        public static void SetDebug(int on)
        {
            Console.SetOut(on != 0 ? s_stdout : TextWriter.Null);
        }

        // ------------------------------------------------------------------------------------------ connection
        [UnmanagedCallersOnly(EntryPoint = "s7p_certificate")]
        public static byte* Certificate(byte* host, int port, int timeoutMs)
        {
            string h = Str(host);
            return Run(w => WriteCertificate(w, PlcClient.GetCertificate(h, port, timeoutMs)));
        }

        /// <summary>New client (not connected yet). Returns a handle > 0, or 0 when host is empty.</summary>
        [UnmanagedCallersOnly(EntryPoint = "s7p_open")]
        public static long Open(byte* host, int port, int timeoutMs)
        {
            try
            {
                var c = new PlcClient(Str(host), port, timeoutMs);
                long id = Interlocked.Increment(ref s_next);
                s_clients[id] = c;
                return id;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_connect")]
        public static byte* Connect(long handle, byte* certSha256, byte* password, byte* user)
        {
            string pin = Str(certSha256), pw = Str(password), u = Str(user);
            return Run(w =>
            {
                Client(handle).Connect(pin, pw, u);
                w.WriteBooleanValue(true);
            });
        }

        /// <summary>1 = s7p_write may write variables (default 0).</summary>
        [UnmanagedCallersOnly(EntryPoint = "s7p_allow_write")]
        public static byte* AllowWrite(long handle, int on)
        {
            return Run(w =>
            {
                Client(handle).AllowWrite = on != 0;
                w.WriteBooleanValue(on != 0);
            });
        }

        /// <summary>Time to wait for the large answers of a browse; takes effect with the next browse.</summary>
        [UnmanagedCallersOnly(EntryPoint = "s7p_set_browse_timeout")]
        public static byte* SetBrowseTimeout(long handle, int timeoutMs)
        {
            return Run(w =>
            {
                if (timeoutMs > 0) Client(handle).BrowseTimeoutMs = timeoutMs;
                w.WriteBooleanValue(true);
            });
        }

        /// <summary>Disconnects and releases the handle.</summary>
        [UnmanagedCallersOnly(EntryPoint = "s7p_close")]
        public static void Close(long handle)
        {
            if (s_clients.TryRemove(handle, out PlcClient c))
            {
                try { c.Dispose(); } catch (Exception) { /* closing anyway */ }
            }
        }

        // ------------------------------------------------------------------------------------------ queries
        [UnmanagedCallersOnly(EntryPoint = "s7p_cpu_state")]
        public static byte* CpuState(long handle)
        {
            return Run(w =>
            {
                var s = Client(handle).GetCpuState();
                w.WriteStartObject();
                w.WriteString("mode", s.Mode);
                w.WriteNumber("raw", s.Raw);
                w.WriteBoolean("verified", s.Verified);
                w.WriteEndObject();
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_cycle_times")]
        public static byte* CycleTimes(long handle)
        {
            return Run(w =>
            {
                var t = Client(handle).GetCycleTimes();
                w.WriteStartObject();
                Num(w, "configured_max_ms", t.ConfiguredMaxMs);
                Num(w, "configured_min_ms", t.ConfiguredMinMs);
                Num(w, "measured_max_ms", t.MeasuredMaxMs);
                Num(w, "measured_min_ms", t.MeasuredMinMs);
                Num(w, "last_ms", t.LastMs);
                w.WriteEndObject();
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_blocks")]
        public static byte* Blocks(long handle, int maxNumber, int maxObNumber)
        {
            return Run(w =>
            {
                var blocks = Client(handle).GetBlocks(maxNumber <= 0 ? 9999 : maxNumber, maxObNumber <= 0 ? 999 : maxObNumber);
                w.WriteStartArray();
                foreach (var b in blocks)
                {
                    w.WriteStartObject();
                    w.WriteString("type", b.Type);
                    w.WriteNumber("number", b.Number);
                    w.WriteString("name", b.Name);
                    w.WriteNumber("language_code", b.LanguageCode);
                    Time(w, "code_changed", b.CodeChanged);
                    Time(w, "interface_changed", b.InterfaceChanged);
                    if (b.StandardAccess.HasValue) w.WriteBoolean("standard_access", b.StandardAccess.Value);
                    else w.WriteNull("standard_access");
                    w.WriteString("rid", b.Rid.ToString("X8"));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_browse")]
        public static byte* Browse(long handle)
        {
            return Run(w =>
            {
                w.WriteStartArray();
                foreach (var v in Client(handle).Browse())
                {
                    w.WriteStartObject();
                    w.WriteString("name", v.Name);
                    w.WriteString("access", v.Access);
                    w.WriteString("type", v.TypeName);
                    w.WriteNumber("softdatatype", v.Softdatatype);
                    w.WriteNumber("optimized_offset", v.OptimizedOffset);
                    w.WriteNumber("standard_offset", v.StandardOffset);
                    w.WriteNumber("standard_bit", v.StandardBit);
                    w.WriteBoolean("read_only", v.ReadOnly);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }

        /// <summary>names_json: JSON array of names or access sequences.</summary>
        [UnmanagedCallersOnly(EntryPoint = "s7p_read")]
        public static byte* Read(long handle, byte* namesJson)
        {
            string json = Str(namesJson);
            return Run(w =>
            {
                var names = Names(json);
                w.WriteStartArray();
                foreach (var r in Client(handle).Read(names))
                {
                    w.WriteStartObject();
                    w.WriteString("name", r.Name);
                    w.WriteBoolean("ok", r.Ok);
                    if (r.Ok)
                    {
                        w.WriteString("type", r.TypeName);
                        w.WritePropertyName("value");
                        Value(w, r.Value);
                        w.WriteString("text", r.Text);
                    }
                    else
                    {
                        w.WriteString("error", r.Error);
                        w.WriteNumber("error_code", r.ErrorCode);
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }

        /// <summary>items_json: JSON array of {"name":...,"value":...}. Needs s7p_allow_write.</summary>
        [UnmanagedCallersOnly(EntryPoint = "s7p_write")]
        public static byte* Write(long handle, byte* itemsJson)
        {
            string json = Str(itemsJson);
            return Run(w =>
            {
                var items = new List<KeyValuePair<string, object>>();
                using (var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json))
                {
                    foreach (var e in doc.RootElement.EnumerateArray())
                        items.Add(new KeyValuePair<string, object>(e.GetProperty("name").GetString(), Plain(e.GetProperty("value"))));
                }
                w.WriteStartArray();
                foreach (var r in Client(handle).Write(items))
                {
                    w.WriteStartObject();
                    w.WriteString("name", r.Name);
                    w.WriteBoolean("ok", r.Ok);
                    if (!r.Ok)
                    {
                        w.WriteString("error", r.Error);
                        w.WriteNumber("error_code", r.ErrorCode);
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }

        /// <summary>True when the program in the CPU changed and the names have to be browsed again (s7p_refresh).</summary>
        [UnmanagedCallersOnly(EntryPoint = "s7p_has_changed")]
        public static byte* HasChanged(long handle, byte* namesJson)
        {
            string json = Str(namesJson);
            return Run(w => w.WriteBooleanValue(Client(handle).HasChanged(Names(json))));
        }

        /// <summary>Forgets the browsed variables; the next browse, read or write asks the CPU again.</summary>
        [UnmanagedCallersOnly(EntryPoint = "s7p_refresh")]
        public static byte* Refresh(long handle)
        {
            return Run(w =>
            {
                Client(handle).Refresh();
                w.WriteBooleanValue(true);
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_read_attributes")]
        public static byte* ReadAttributes(long handle, uint rid, byte* idsJson)
        {
            string json = Str(idsJson);
            return Run(w =>
            {
                var ids = new List<uint>();
                using (var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json))
                {
                    foreach (var e in doc.RootElement.EnumerateArray()) ids.Add(e.GetUInt32());
                }
                w.WriteStartArray();
                foreach (var a in Client(handle).ReadAttributes(rid, ids))
                {
                    w.WriteStartObject();
                    w.WriteNumber("id", a.Id);
                    w.WriteBoolean("ok", a.Ok);
                    if (a.Ok)
                    {
                        w.WriteString("type", a.TypeName);
                        w.WritePropertyName("value");
                        Value(w, a.Value);
                        w.WriteString("text", a.Text);
                    }
                    else
                    {
                        w.WriteNumber("error_code", a.ErrorCode);
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_alarms")]
        public static byte* Alarms(long handle, int languageId)
        {
            return Run(w =>
            {
                w.WriteStartArray();
                foreach (var a in Client(handle).GetActiveAlarms(languageId <= 0 ? 1033 : languageId))
                {
                    w.WriteStartObject();
                    w.WriteString("cpu_alarm_id", a.CpuAlarmId.ToString(CultureInfo.InvariantCulture));
                    w.WriteString("state", a.State);
                    Time(w, "timestamp", a.Timestamp);
                    Time(w, "ack_timestamp", a.AckTimestamp);
                    w.WriteNumber("priority", a.Priority);
                    w.WriteNumber("alarm_class", a.AlarmClass);
                    w.WriteNumber("alarm_domain", a.AlarmDomain);
                    w.WriteNumber("message_type", a.MessageType);
                    w.WriteNumber("all_states_info", a.AllStatesInfo);
                    w.WriteNumber("sequence_counter", a.SequenceCounter);
                    w.WriteNumber("language_id", a.LanguageId);
                    w.WriteString("text", a.Text);
                    w.WriteString("infotext", a.Infotext);
                    w.WriteStartArray("additional_texts");
                    foreach (string s in a.AdditionalTexts) w.WriteStringValue(s);
                    w.WriteEndArray();
                    w.WriteStartArray("associated_values");
                    foreach (string s in a.AssociatedValues) w.WriteStringValue(s);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "s7p_comments")]
        public static byte* Comments(long handle, uint rid)
        {
            return Run(w =>
            {
                var c = Client(handle).GetComments(rid);
                w.WriteStartObject();
                w.WriteString("rid", c.Rid.ToString("X8"));
                w.WriteString("line_comments_xml", c.LineCommentsXml);
                w.WriteString("block_comment_xml", c.BlockCommentXml);
                w.WriteEndObject();
            });
        }

        // ------------------------------------------------------------------------------------------ helpers
        private static PlcClient Client(long handle)
        {
            if (!s_clients.TryGetValue(handle, out PlcClient c)) throw new S7PlusException("Invalid handle.");
            return c;
        }

        private static List<string> Names(string json)
        {
            var names = new List<string>();
            using (var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json))
            {
                foreach (var e in doc.RootElement.EnumerateArray()) names.Add(e.GetString());
            }
            return names;
        }

        private static object Plain(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.String: return e.GetString();
                case JsonValueKind.Number:
                    if (e.TryGetInt64(out long l)) return l;
                    if (e.TryGetUInt64(out ulong u)) return u;
                    return e.GetDouble();
                default: return null;                           // the conversion refuses it for the item
            }
        }

        private static string Str(byte* p)
        {
            return p == null ? null : Marshal.PtrToStringUTF8((IntPtr)p);
        }

        private static byte* Run(Action<Utf8JsonWriter> result)
        {
            var buffer = new MemoryStream();
            try
            {
                using (var w = new Utf8JsonWriter(buffer))
                {
                    w.WriteStartObject();
                    w.WriteBoolean("ok", true);
                    w.WritePropertyName("result");
                    result(w);
                    w.WriteEndObject();
                }
            }
            catch (Exception e)
            {
                buffer = new MemoryStream();
                using (var w = new Utf8JsonWriter(buffer))
                {
                    w.WriteStartObject();
                    w.WriteBoolean("ok", false);
                    w.WriteString("error", e.Message);
                    var s7 = e as S7PlusException;
                    w.WriteNumber("code", s7 != null ? s7.Code : 0);
                    if (s7 != null && s7.Step != null) w.WriteString("step", s7.Step);
                    else w.WriteNull("step");
                    w.WriteString("exception", e.GetType().Name);
                    w.WriteEndObject();
                }
            }
            byte[] bytes = buffer.ToArray();
            byte* p = (byte*)NativeMemory.Alloc((nuint)bytes.Length + 1);
            Marshal.Copy(bytes, 0, (IntPtr)p, bytes.Length);
            p[bytes.Length] = 0;
            return p;
        }

        private static void Num(Utf8JsonWriter w, string name, double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) w.WriteNull(name);
            else w.WriteNumber(name, Math.Round(v, 6));
        }

        private static void Time(Utf8JsonWriter w, string name, DateTime? t)
        {
            if (t.HasValue) w.WriteString(name, t.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            else w.WriteNull(name);
        }

        private static void WriteCertificate(Utf8JsonWriter w, CertificateInfo c)
        {
            w.WriteStartObject();
            w.WriteString("sha256", c.Sha256);
            w.WriteString("subject", c.Subject);
            w.WriteString("issuer", c.Issuer);
            Time(w, "not_before", c.Subject == null ? (DateTime?)null : c.NotBefore);
            Time(w, "not_after", c.Subject == null ? (DateTime?)null : c.NotAfter);
            w.WriteBoolean("self_signed", c.SelfSigned);
            w.WriteString("der_base64", Convert.ToBase64String(c.Der));
            w.WriteEndObject();
        }

        private static void Value(Utf8JsonWriter w, object v)
        {
            switch (v)
            {
                case null: w.WriteNullValue(); return;
                case bool b: w.WriteBooleanValue(b); return;
                case string s: w.WriteStringValue(s); return;
                case float f: if (float.IsNaN(f) || float.IsInfinity(f)) w.WriteStringValue(f.ToString(CultureInfo.InvariantCulture)); else w.WriteNumberValue(f); return;
                case double d: if (double.IsNaN(d) || double.IsInfinity(d)) w.WriteStringValue(d.ToString(CultureInfo.InvariantCulture)); else w.WriteNumberValue(d); return;
                case byte x: w.WriteNumberValue(x); return;
                case sbyte x: w.WriteNumberValue(x); return;
                case short x: w.WriteNumberValue(x); return;
                case ushort x: w.WriteNumberValue(x); return;
                case int x: w.WriteNumberValue(x); return;
                case uint x: w.WriteNumberValue(x); return;
                case long x: w.WriteNumberValue(x); return;
                case ulong x: w.WriteNumberValue(x); return;
                case DateTime t: w.WriteStringValue(t.ToString("o", CultureInfo.InvariantCulture)); return;
                case Array a:
                    w.WriteStartArray();
                    foreach (object o in a) Value(w, o);
                    w.WriteEndArray();
                    return;
                default: w.WriteStringValue(Convert.ToString(v, CultureInfo.InvariantCulture)); return;
            }
        }
    }
}
