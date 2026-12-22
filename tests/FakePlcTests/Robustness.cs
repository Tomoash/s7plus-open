// Offline tests of the receive thread, closing and the messages of the driver. They need no OpenSSL, so they also run on
// .NET Framework (dotnet run -f net472, Windows).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using S7CommPlusDriver;

static class Robustness
{
    const string OpenConnectionArg = "--end-with-open-connection";

    /// <summary>Second process of <see cref="OpenConnectionDoesNotKeepTheProgram"/>: leaves Main with an open connection.</summary>
    public static bool RunChild(string[] args)
    {
        if (args.Length != 1 || args[0] != OpenConnectionArg) return false;
        var plc = new FakePlc(null) { SilentAfterConnect = true };
        var client = new S7Client { PLCPort = plc.Port };
        client.SetConnectionParams("127.0.0.1", 0x0600, Encoding.ASCII.GetBytes("SIMATIC-ROOT-HMI"));
        Console.Error.WriteLine("child: connect " + client.Connect());
        GC.KeepAlive(client);
        return true;
    }

    public static void Run(Action<string, bool, string> check, TextWriter console)
    {
        InvalidData(check);
        ClosingInTwoThreads(check);
        OpenConnectionDoesNotKeepTheProgram(check);
        Messages(check, console);
    }

    /// <summary>
    /// Data that is no S7CommPlus: the connection ends at once with an error. Before, the exception in the receive thread
    /// ended the whole process.
    /// </summary>
    static void InvalidData(Action<string, bool, string> check)
    {
        foreach (byte[] garbage in new[]
        {
            new byte[] { 0x72 }, new byte[] { 0x72, 0x01, 0x10, 0x00, 0x32 }, new byte[] { 0x72, 0xFE, 0x00, 0x20, 0x01 },
        })
        {
            using (var plc = new FakePlc(null) { InitSslAnswer = garbage })
                CheckAnswer(check, "invalid data " + BitConverter.ToString(garbage), plc, S7Consts.errIsoInvalidPDU);
        }
        // the length in the TPKT header is smaller than the header / larger than the receive buffer
        foreach (byte[] packet in new[] { new byte[] { 3, 0, 0, 5, 2, 0xF0, 0x80 }, new byte[4096] })
        {
            if (packet.Length > 7) { packet[0] = 3; packet[2] = 0x0F; packet[3] = 0xFF; }
            using (var plc = new FakePlc(null) { RawAnswer = packet })
                CheckAnswer(check, "TPKT with length " + ((packet[2] << 8) | packet[3]), plc, S7Consts.errTCPDataReceive);
        }
    }

    static void CheckAnswer(Action<string, bool, string> check, string name, FakePlc plc, int expected)
    {
        var c = new S7CommPlusConnection { Port = plc.Port };
        var time = Stopwatch.StartNew();
        int res = c.Connect("127.0.0.1", "", "", 4000);
        check(name + " -> error without waiting", res == expected && time.ElapsedMilliseconds < 2000,
              "res=0x" + res.ToString("X") + " after " + time.ElapsedMilliseconds + " ms");
    }

    /// <summary>The receive thread closes the socket after an error while the caller sends or disconnects.</summary>
    static void ClosingInTwoThreads(Action<string, bool, string> check)
    {
        Type type = typeof(S7Client).Assembly.GetType("S7CommPlusDriver.MsgSocket", true);
        MethodInfo create = type.GetMethod("CreateSocket", BindingFlags.Instance | BindingFlags.NonPublic);
        var close = type.GetMethod("Close");
        var connected = type.GetProperty("Connected").GetGetMethod();
        object socket = Activator.CreateInstance(type);
        string error = "";
        const int rounds = 20000;
        using (var barrier = new Barrier(3))
        {
            ThreadStart Loop(Action<object> action) => () =>
            {
                for (int i = 0; i < rounds; i++)
                {
                    barrier.SignalAndWait();
                    try { action(socket); }
                    catch (Exception e) { error = (e.InnerException ?? e).GetType().Name + " in round " + i; }
                    barrier.SignalAndWait();
                }
            };
            var closing = (Action)Delegate.CreateDelegate(typeof(Action), socket, close);
            var asking = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), socket, connected);
            var creating = (Action)Delegate.CreateDelegate(typeof(Action), socket, create);
            var a = new Thread(Loop(_ => closing())) { IsBackground = true };
            var b = new Thread(Loop(_ => { asking(); closing(); })) { IsBackground = true };
            a.Start();
            b.Start();
            for (int i = 0; i < rounds; i++)
            {
                creating();
                barrier.SignalAndWait();
                barrier.SignalAndWait();
            }
            a.Join();
            b.Join();
        }
        check("the socket can be closed by two threads at once", error == "", error);
    }

    static void OpenConnectionDoesNotKeepTheProgram(Action<string, bool, string> check)
    {
        var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, OpenConnectionArg)
        {
            UseShellExecute = false, RedirectStandardError = true,
        };
        using (var child = Process.Start(start))
        {
            bool ended = child.WaitForExit(15000);
            if (!ended) child.Kill();
            string text = child.StandardError.ReadToEnd().Trim();
            check("a connection that was not closed does not keep the program from ending", ended && text == "child: connect 0", text);
        }
    }

    static void Messages(Action<string, bool, string> check, TextWriter console)
    {
        Action<string> before = DriverLog.Writer;
        try
        {
            var lines = new List<string>();
            string shown = console.ToString();
            DriverLog.Writer = text => { lock (lines) lines.Add(text); };
            BrokenConnect();
            check("messages go to DriverLog.Writer and not to the console", lines.Count > 0 && console.ToString() == shown,
                  lines.Count + " lines, console: " + console.ToString().Substring(shown.Length));
            DriverLog.Writer = text => throw new InvalidOperationException("log is full");
            int res = BrokenConnect();
            check("a failing Writer does not change the result", res == S7Consts.errIsoInvalidPDU, "res=0x" + res.ToString("X"));
            DriverLog.Writer = null;
            BrokenConnect();
            check("Writer = null: no messages", console.ToString() == shown, "");
        }
        finally
        {
            DriverLog.Writer = before;
        }
    }

    static int BrokenConnect()
    {
        using (var plc = new FakePlc(null) { InitSslAnswer = new byte[] { 0x72 } })
            return new S7CommPlusConnection { Port = plc.Port }.Connect("127.0.0.1", "", "", 4000);
    }
}
