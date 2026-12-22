// Offline test of the certificate handling added to S7CommPlusDriver (see ../../UPSTREAM.md).
// A fake PLC on 127.0.0.1 speaks just enough ISO-on-TCP + S7CommPlus to reach the TLS handshake:
// COTP connect, InitSSL, TLS 1.3 (SslStream inside COTP data packets), one answer to the first request.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using S7CommPlusDriver;

static class Program
{
    static int failed = 0;

    static void Check(string name, bool ok, string detail = "")
    {
        Console.Error.WriteLine((ok ? "ok    " : "FAIL  ") + name + (ok || detail == "" ? "" : "  -> " + detail));
        if (!ok) failed++;
    }

    static X509Certificate2 MakeCert(string cn)
    {
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var req = new CertificateRequest("CN=" + cn, key, HashAlgorithmName.SHA256);
            var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            return new X509Certificate2(cert.Export(X509ContentType.Pfx));
        }
    }

    static string Sha256Hex(byte[] data)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    static int Main()
    {
        // OpenSSL is found by the driver (OpenSsl.Resolver: S7PLUS_OPENSSL_DIR, then the platform names)
        var silent = new StringWriter();
        Console.SetOut(silent);                       // the driver logs to stdout

        string work = Path.Combine(Path.GetTempPath(), "s7plus_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        Directory.SetCurrentDirectory(work);
        try
        {
            using (var cert = MakeCert("fake-plc"))
            using (var other = MakeCert("other-plc"))
            {
                string fp = Sha256Hex(cert.RawData);

                // 1) handshake only: certificate is reported, nothing else happens
                using (var plc = new FakePlc(cert))
                {
                    var c = new S7CommPlusConnection { Port = plc.Port, HandshakeOnly = true };
                    int res = c.Connect("127.0.0.1", "", "", 4000);
                    Check("handshake only returns 0", res == 0, "res=0x" + res.ToString("X"));
                    Check("fingerprint equals SHA-256 of the server certificate", c.PeerCertificateSha256 == fp,
                          c.PeerCertificateSha256 + " vs " + fp);
                    Check("DER equals the server certificate", c.PeerCertificateDer != null
                          && Convert.ToBase64String(c.PeerCertificateDer) == Convert.ToBase64String(cert.RawData));
                    Check("no key log is written by default", Directory.GetFiles(work).Length == 0,
                          string.Join(",", Directory.GetFiles(work)));
                    Check("fake PLC saw a TLS 1.3 session", plc.WaitDone() && plc.Protocol == SslProtocols.Tls13, plc.Error);
                }

                // 2) pin of another certificate: refused before the session is set up
                using (var plc = new FakePlc(cert))
                {
                    var c = new S7CommPlusConnection { Port = plc.Port, PinnedCertificateSha256 = Sha256Hex(other.RawData) };
                    int res = c.Connect("127.0.0.1", "secret", "", 4000);
                    Check("wrong pin -> errTlsCertificateMismatch", res == S7Consts.errTlsCertificateMismatch, "res=0x" + res.ToString("X"));
                    plc.WaitDone();
                    Check("nothing was sent after the first request", plc.RequestsAfterHandshake == 1,
                          "requests=" + plc.RequestsAfterHandshake);
                }

                // 3) matching pin in the form people copy from a certificate dialog (colons, upper case)
                using (var plc = new FakePlc(cert))
                {
                    string dialog = string.Join(":", System.Text.RegularExpressions.Regex.Split(fp.ToUpperInvariant(), "(?<=\\G..)(?!$)"));
                    var c = new S7CommPlusConnection { Port = plc.Port, PinnedCertificateSha256 = dialog, HandshakeOnly = true };
                    int res = c.Connect("127.0.0.1", "", "", 4000);
                    Check("matching pin (AA:BB:.. form) is accepted", res == 0, "res=0x" + res.ToString("X"));
                }

                // 4) key log only on request
                using (var plc = new FakePlc(cert))
                {
                    string log = Path.Combine(work, "keys.log");
                    var c = new S7CommPlusConnection { Port = plc.Port, HandshakeOnly = true, KeyLogFile = log };
                    int res = c.Connect("127.0.0.1", "", "", 4000);
                    Check("key log is written when KeyLogFile is set", res == 0 && File.Exists(log) && new FileInfo(log).Length > 0,
                        "res=0x" + res.ToString("X") + " step " + c.ConnectStep + " file " + File.Exists(log) + " " + plc.Error);
                }

                // 6) the ClientHello fits into one TPDU whatever OpenSSL is installed (3.5 adds a post-quantum key share)
                using (var plc = new FakePlc(cert))
                {
                    var c = new S7CommPlusConnection { Port = plc.Port, HandshakeOnly = true };
                    int res = c.Connect("127.0.0.1", "", "", 4000);
                    plc.WaitDone();
                    Check("ClientHello with classic groups is small", res == 0 && plc.LargestTlsPacket > 0 && plc.LargestTlsPacket < 600,
                          "res=0x" + res.ToString("X") + " largest=" + plc.LargestTlsPacket);
                    Check("driver reports the step and the packet size", c.ConnectStep == "tls" && c.MaxTlsPacket == plc.LargestTlsPacket,
                          c.ConnectStep + " " + c.MaxTlsPacket + " vs " + plc.LargestTlsPacket);
                }

                // 7) default OpenSSL groups: a large ClientHello is cut into TPDUs instead of being lost
                using (var plc = new FakePlc(cert))
                {
                    var c = new S7CommPlusConnection { Port = plc.Port, HandshakeOnly = true, TlsGroups = "" };
                    int res = c.Connect("127.0.0.1", "", "", 4000);
                    plc.WaitDone();
                    Check("handshake with the OpenSSL default groups works", res == 0 && plc.LargestTlsPacket <= 1017,
                          "res=0x" + res.ToString("X") + " largest=" + plc.LargestTlsPacket + " " + plc.Error);
                    Console.Error.WriteLine("      default groups: largest packet " + plc.LargestTlsPacket + " B, fragments without EOT " + plc.NotLastPackets);
                }

                // 8) S7PlusOpen: certificate, pin required, wrong pin, unreachable port
                using (var plc = new FakePlc(cert))
                {
                    var info = S7PlusOpen.PlcClient.GetCertificate("127.0.0.1", plc.Port, 4000);
                    Check("S7PlusOpen.GetCertificate reports the fingerprint",
                          info.Sha256.Replace(":", "").ToLowerInvariant() == fp && info.Subject == "CN=fake-plc" && info.SelfSigned,
                          info.Sha256 + " " + info.Subject);
                }
                using (var client = new S7PlusOpen.PlcClient("127.0.0.1", 1, 1000))
                {
                    bool refused = false;
                    try { client.Connect(""); } catch (S7PlusOpen.S7PlusException) { refused = true; }
                    Check("S7PlusOpen.Connect without a pin is refused", refused);
                    string step = null;
                    try { client.Connect(fp); } catch (S7PlusOpen.S7PlusException e) { step = e.Step; }
                    Check("S7PlusOpen.Connect to a closed port fails in step tcp", step == "tcp", step ?? "no error");
                }
                using (var plc = new FakePlc(cert))
                using (var client = new S7PlusOpen.PlcClient("127.0.0.1", plc.Port, 4000))
                {
                    int code = 0;
                    try { client.Connect(Sha256Hex(other.RawData), "secret"); } catch (S7PlusOpen.S7PlusException e) { code = e.Code; }
                    plc.WaitDone();
                    Check("S7PlusOpen.Connect with a wrong pin -> certificate mismatch", code == S7Consts.errTlsCertificateMismatch,
                          "code=0x" + code.ToString("X"));
                    bool notConnected = false;
                    try { client.GetCpuState(); } catch (S7PlusOpen.S7PlusException) { notConnected = true; }
                    Check("S7PlusOpen queries without a connection raise", notConnected && !client.Connected);
                }

                // 5) a PLC that refuses InitSSL must not look like a successful connection
                using (var plc = new FakePlc(cert) { BreakInitSsl = true })
                {
                    var c = new S7CommPlusConnection { Port = plc.Port };
                    int res = c.Connect("127.0.0.1", "", "", 2000);
                    Check("broken InitSSL answer -> error, not 0", res != 0, "res=0x" + res.ToString("X"));
                }

                // 9) data that is no S7CommPlus: the connection ends at once with an error. Before, the exception in the
                //    receive thread ended the whole process.
                foreach (byte[] garbage in new[]
                {
                    new byte[] { 0x72 }, new byte[] { 0x72, 0x01, 0x10, 0x00, 0x32 }, new byte[] { 0x72, 0xFE, 0x00, 0x20, 0x01 },
                })
                {
                    using (var plc = new FakePlc(cert) { InitSslAnswer = garbage })
                    {
                        var c = new S7CommPlusConnection { Port = plc.Port };
                        var time = System.Diagnostics.Stopwatch.StartNew();
                        int res = c.Connect("127.0.0.1", "", "", 4000);
                        Check("invalid data " + BitConverter.ToString(garbage) + " -> errIsoInvalidPDU without waiting",
                              res == S7Consts.errIsoInvalidPDU && time.ElapsedMilliseconds < 2000,
                              "res=0x" + res.ToString("X") + " after " + time.ElapsedMilliseconds + " ms");
                    }
                }
            }
        }
        catch (Exception e)
        {
            Check("no exception", false, e.ToString());
        }
        finally
        {
            Directory.SetCurrentDirectory(Path.GetTempPath());
            try { Directory.Delete(work, true); } catch { }
        }
        Console.Error.WriteLine(failed == 0 ? "ALL OK" : failed + " FAILED");
        return failed == 0 ? 0 : 1;
    }
}

/// <summary>COTP data packets (TPKT + 02 F0 80) as a byte stream, for SslStream on the server side.</summary>
class IsoStream : Stream
{
    readonly NetworkStream net;
    byte[] pending = new byte[0];
    int pendingPos = 0;

    public FakePlc Owner;
    public IsoStream(NetworkStream n) { net = n; }

    public static byte[] ReadPacket(NetworkStream n)
    {
        byte[] hdr = ReadExact(n, 4);
        if (hdr == null) return null;
        int size = (hdr[2] << 8) | hdr[3];
        byte[] rest = ReadExact(n, size - 4);
        if (rest == null) return null;
        byte[] all = new byte[size];
        Buffer.BlockCopy(hdr, 0, all, 0, 4);
        Buffer.BlockCopy(rest, 0, all, 4, rest.Length);
        return all;
    }

    static byte[] ReadExact(NetworkStream n, int count)
    {
        byte[] buf = new byte[count];
        int got = 0;
        while (got < count)
        {
            int r = n.Read(buf, got, count - got);
            if (r <= 0) return null;
            got += r;
        }
        return buf;
    }

    public static void WriteData(NetworkStream n, byte[] data, int offset, int count)
    {
        while (count > 0)
        {
            int chunk = Math.Min(count, 900);
            byte[] p = new byte[7 + chunk];
            p[0] = 3; p[1] = 0; p[2] = (byte)((7 + chunk) >> 8); p[3] = (byte)((7 + chunk) & 0xFF);
            p[4] = 2; p[5] = 0xF0; p[6] = 0x80;
            Buffer.BlockCopy(data, offset, p, 7, chunk);
            n.Write(p, 0, p.Length);
            offset += chunk; count -= chunk;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        while (pendingPos >= pending.Length)
        {
            byte[] p = ReadPacket(net);
            if (p == null) return 0;
            // a real CPU does not answer a TPDU longer than the size from the connection request (1024)
            if (p.Length - 4 > 1024) return 0;
            if (Owner != null)
            {
                if (p.Length - 7 > Owner.LargestTlsPacket) Owner.LargestTlsPacket = p.Length - 7;
                if ((p[6] & 0x80) == 0) Owner.NotLastPackets++;
            }
            pending = new byte[p.Length - 7];
            Buffer.BlockCopy(p, 7, pending, 0, pending.Length);
            pendingPos = 0;
        }
        int n = Math.Min(count, pending.Length - pendingPos);
        Buffer.BlockCopy(pending, pendingPos, buffer, offset, n);
        pendingPos += n;
        return n;
    }

    public override void Write(byte[] buffer, int offset, int count) { WriteData(net, buffer, offset, count); }
    public override void Flush() { net.Flush(); }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
    public override void SetLength(long value) { throw new NotSupportedException(); }
}

class FakePlc : IDisposable
{
    readonly TcpListener listener;
    readonly X509Certificate2 cert;
    readonly Thread thread;
    readonly ManualResetEvent done = new ManualResetEvent(false);
    public int Port { get; }
    public bool BreakInitSsl = false;
    public byte[] InitSslAnswer = null;   // sent instead of the InitSSL answer
    public SslProtocols Protocol = SslProtocols.None;
    public int RequestsAfterHandshake = 0;
    public int LargestTlsPacket = 0;      // user data of the largest ISO packet received after InitSSL
    public int NotLastPackets = 0;        // data TPDUs without the end-of-TSDU flag
    public string Error = "";

    public FakePlc(X509Certificate2 certificate)
    {
        cert = certificate;
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        thread = new Thread(Run) { IsBackground = true };
        thread.Start();
    }

    public bool WaitDone() { return done.WaitOne(5000); }

    static byte[] Frame(byte version, byte[] data)
    {
        byte[] f = new byte[4 + data.Length + 4];
        f[0] = 0x72; f[1] = version; f[2] = (byte)(data.Length >> 8); f[3] = (byte)(data.Length & 0xFF);
        Buffer.BlockCopy(data, 0, f, 4, data.Length);
        f[4 + data.Length] = 0x72; f[5 + data.Length] = version;
        return f;
    }

    void Run()
    {
        try
        {
            using (TcpClient client = listener.AcceptTcpClient())
            using (NetworkStream net = client.GetStream())
            {
                net.ReadTimeout = 4000;
                // COTP connection request -> connection confirm (36 bytes, PDU type 0xD0)
                if (IsoStream.ReadPacket(net) == null) return;
                byte[] cc = new byte[36];
                cc[0] = 3; cc[3] = 36; cc[4] = 31; cc[5] = 0xD0;
                net.Write(cc, 0, cc.Length);

                // InitSSL request (plain) -> response: opcode 0x32, function 0x05B3, same sequence number, return 0
                byte[] req = IsoStream.ReadPacket(net);
                if (req == null) return;
                byte version = req[8];
                byte seqHi = req[7 + 4 + 7], seqLo = req[7 + 4 + 8];
                byte[] ok = { 0x32, 0, 0, 0x05, 0xB3, 0, 0, seqHi, seqLo, 0, 0 };
                if (BreakInitSsl) ok[0] = 0x33;
                byte[] answer = InitSslAnswer ?? Frame(version, ok);
                IsoStream.WriteData(net, answer, 0, answer.Length);
                if (BreakInitSsl) { Thread.Sleep(300); return; }
                if (InitSslAnswer != null) { Thread.Sleep(3000); return; }

                var iso = new IsoStream(net) { Owner = this };
                using (var ssl = new SslStream(iso, false))
                {
                    ssl.AuthenticateAsServer(cert, false, SslProtocols.Tls13, false);
                    Protocol = ssl.SslProtocol;
                    byte[] buf = new byte[4096];
                    while (true)
                    {
                        int n;
                        try { n = ssl.Read(buf, 0, buf.Length); } catch (IOException) { break; }
                        if (n <= 0) break;
                        RequestsAfterHandshake++;
                        // any complete S7CommPlus PDU: the client checks the certificate before it looks at it
                        byte[] any = Frame(buf[1], new byte[] { 0x32, 0, 0, 0x04, 0xCA, 0, 0, 0, 1, 0, 0 });
                        ssl.Write(any, 0, any.Length);
                        ssl.Flush();
                    }
                }
            }
        }
        catch (Exception e)
        {
            Error = e.GetType().Name + ": " + e.Message;
        }
        finally
        {
            done.Set();
        }
    }

    public void Dispose()
    {
        try { listener.Stop(); } catch { }
    }
}
