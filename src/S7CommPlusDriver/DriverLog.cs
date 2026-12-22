// BA: messages of the driver. Upstream wrote them with Console.WriteLine: a service has no console, and a program with
// its own output does not want them in it.
using System;

namespace S7CommPlusDriver
{
    /// <summary>Messages of the driver (connection steps, errors in answers). Default: the console, as in upstream.</summary>
    public static class DriverLog
    {
        /// <summary>
        /// Receives every message; null = no messages. Set it once at the start of the program. It is called from the
        /// thread of the caller and from the receive thread.
        /// </summary>
        public static Action<string> Writer = text => Console.WriteLine(text);

        internal static void WriteLine(string text)
        {
            Action<string> writer = Writer;
            if (writer == null) return;
            try { writer(text); }
            catch (Exception) { /* a failing log must not end the connection */ }
        }
    }
}
