using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ElevateGate.Crypto
{
    public sealed class FieldProtector
    {
        public const string Prefix = "enc:";
        private readonly byte[] _key;

        public FieldProtector(byte[] key)
        {
            if (key == null || key.Length != 32) throw new ArgumentException("Key must be 32 bytes");
            _key = key;
        }

        public bool IsProtected(string value) => !string.IsNullOrEmpty(value) && value.StartsWith(Prefix);

        public string Protect(string plaintext)
        {
            using (var aes = new AesCryptoServiceProvider())
            {
                aes.Key = _key;
                aes.GenerateIV();
                var iv = aes.IV;

                using (var ms = new MemoryStream())
                {
                    ms.Write(iv, 0, iv.Length); // Сохраняем IV в начало
                    using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                    using (var sw = new StreamWriter(cs))
                    {
                        sw.Write(plaintext);
                    }
                    return Prefix + Convert.ToBase64String(ms.ToArray());
                }
            }
        }

        public string Unprotect(string protectedValue)
        {
            if (!IsProtected(protectedValue)) throw new FormatException("Value is not protected");
            var blob = Convert.FromBase64String(protectedValue.Substring(Prefix.Length));
            if (blob.Length < 16) throw new FormatException("Invalid blob");

            using (var aes = new AesCryptoServiceProvider())
            {
                aes.Key = _key;
                var iv = new byte[16];
                Buffer.BlockCopy(blob, 0, iv, 0, 16);
                aes.IV = iv;

                using (var ms = new MemoryStream(blob, 16, blob.Length - 16))
                using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Read))
                using (var sr = new StreamReader(cs))
                {
                    return sr.ReadToEnd();
                }
            }
        }

        public string UnprotectOrPlain(string value) => IsProtected(value) ? Unprotect(value) : (value ?? "");
    }
}