// Names of the OpenSSL 3 libraries this build binds to (naming used by CPython for Windows).
namespace OpenSsl
{
    internal static class DllNames
    {
        public const string Crypto = "libcrypto-3.dll";
        public const string Ssl = "libssl-3.dll";
    }
}
