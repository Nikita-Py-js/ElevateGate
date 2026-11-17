using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace ElevateGate.Crypto
{
    public sealed class SecretKeyStore
    {
        private readonly string _keyFilePath;
        public SecretKeyStore(string keyFilePath) => _keyFilePath = keyFilePath;

        public byte[] GetOrCreateKey()
        {
            if (File.Exists(_keyFilePath))
            {
                var protectedBlob = File.ReadAllBytes(_keyFilePath);
                return ProtectedData.Unprotect(protectedBlob, null, DataProtectionScope.LocalMachine);
            }

            var key = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);

            var blob = ProtectedData.Protect(key, null, DataProtectionScope.LocalMachine);
            Directory.CreateDirectory(Path.GetDirectoryName(_keyFilePath));
            File.WriteAllBytes(_keyFilePath, blob);
            RestrictFileAcl(_keyFilePath);
            return key;
        }

        private static void RestrictFileAcl(string path)
        {
            var fi = new FileInfo(path);
            var security = fi.GetAccessControl();
            security.SetAccessRuleProtection(true, false);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
            fi.SetAccessControl(security);
        }
    }
}