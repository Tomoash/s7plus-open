// Names of the OpenSSL 3 libraries this build binds to (official OpenSSL naming for Windows x64).
namespace OpenSsl
{
    internal static class DllNames
    {
        public const string Crypto = "libcrypto-3-x64.dll";
        public const string Ssl = "libssl-3-x64.dll";
    }
}
