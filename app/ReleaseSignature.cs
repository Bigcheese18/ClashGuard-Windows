using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ClashGuard
{
    /// <summary>
    /// The signature the updater checks before it installs a release. GitHub's SHA-256 only shows
    /// the download is the file on the release page: whoever can change that page (a stolen account
    /// or token) can change the zip and its checksum together. The .sig is made offline with the
    /// maintainer's private key (app\sign-release.ps1) and checked here with the public key below.
    /// The signed text: "ClashGuard release", the zip's file name and its SHA-256 (lower-case hex),
    /// one per line, UTF-8; RSA PKCS#1 v1.5 with SHA-256. The name carries the version, so a signed
    /// older release cannot pass for a newer one.
    /// </summary>
    static class ReleaseSignature
    {
        // The release signing key's public half (RSA 3072); sign-release.ps1 refuses a key that is not this one.
        const string Modulus = "sRPA20mHcpKV7+okur3U/Sgj6TEZXFqJNjngtpTuyUYIalGDoMAC+DwxoYRuOceOKDse9I0mQlEA+HZ4saR3YF8TU/qq8TG/1SFTuGrRiBVzeV635q1W5p9H0gW2MDSEZpUzuieWWATxDg6IUtyfRd6c8Abc5QhAupvjP0o22E82k2GIG6rEy809CZbmmzJZdzqsCzOIy8Sly0U8euOBT3E65cr0uzpZuWK8bs71CJS98W5iuGGtOFMTt4eJxjRgZIpOW8MCbgLt2CdOmEI1MWj1LVIuaMoWEWhngp15DesZClgsLYxhTr3zMr+6MMUVQzuxZ57uErpujndyevSOV9aVg+n4iI3sfD/AMR3Pcdk8rJ4d8dZsPzJCdA5rPpYx0ZNgc6gdWIL2ltE3fudu9N7bjz0+cT0SXzpOy7U4XrwPk0UtXF0cqLcHr7xDPkEUv8lM3qNmMgmIC0pceLUygvK8Z6BaZYONYKX9TKXWxWdlaZW0zPhjXCPfPhF7r7q9";
        const string Exponent = "AQAB";

        public static RSAParameters PublicKey
        {
            get { return new RSAParameters { Modulus = Convert.FromBase64String(Modulus), Exponent = Convert.FromBase64String(Exponent) }; }
        }

        /// <summary>A public key in .NET's XML form (what sign-release.ps1 writes); for tests.</summary>
        public static RSAParameters ParseXml(string xml)
        {
            Match m = Regex.Match(xml, "<Modulus>([^<]+)</Modulus>"), e = Regex.Match(xml, "<Exponent>([^<]+)</Exponent>");
            if (!m.Success || !e.Success) throw new FormatException("not an RSA key in XML form");
            return new RSAParameters { Modulus = Convert.FromBase64String(m.Groups[1].Value.Trim()), Exponent = Convert.FromBase64String(e.Groups[1].Value.Trim()) };
        }

        public static byte[] Message(string zipName, string sha256Hex)
        {
            return Encoding.UTF8.GetBytes("ClashGuard release\n" + zipName + "\n" + sha256Hex.ToLowerInvariant());
        }

        /// <summary>True when <paramref name="sigBase64"/> is the release key's signature of this zip.</summary>
        public static bool Verify(string zipName, string sha256Hex, string sigBase64, RSAParameters key)
        {
            byte[] sig;
            try { sig = Convert.FromBase64String((sigBase64 ?? "").Trim()); }
            catch (FormatException) { return false; }
            if (sig.Length == 0) return false;
            // RSACng: no CSP key container, so it also works where the user profile is not writable.
            using (var rsa = new RSACng())
            {
                rsa.ImportParameters(key);
                return rsa.VerifyData(Message(zipName, sha256Hex), sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
        }

        public static bool Verify(string zipName, string sha256Hex, string sigBase64)
        {
            return Verify(zipName, sha256Hex, sigBase64, PublicKey);
        }

        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (FileStream f = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>
        /// --sign-selftest: a throwaway key signs a release and the checks behave (good signature,
        /// another file, another name, another key, garbage); the built-in key loads. "PASS ..." or "FAIL ...".
        /// </summary>
        public static string SelfTest()
        {
            try
            {
                string name = "ClashGuard-v1.2.3.zip", sha = new string('a', 64);
                byte[] sig;
                RSAParameters pub, other;
                using (var k = new RSACng(3072))
                {
                    sig = k.SignData(Message(name, sha), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    pub = k.ExportParameters(false);
                }
                using (var k2 = new RSACng(3072)) other = k2.ExportParameters(false);
                string b64 = Convert.ToBase64String(sig);
                if (!Verify(name, sha, b64, pub)) return "FAIL good signature rejected";
                if (!Verify(name, sha.ToUpperInvariant(), b64, pub)) return "FAIL upper-case hex rejected";
                if (Verify(name, new string('b', 64), b64, pub)) return "FAIL another file accepted";
                if (Verify("ClashGuard-v9.9.9.zip", sha, b64, pub)) return "FAIL another name accepted";
                if (Verify(name, sha, b64, other)) return "FAIL another key accepted";
                if (Verify(name, sha, "not base64!", pub) || Verify(name, sha, "", pub)) return "FAIL garbage accepted";
                if (Verify(name, sha, b64)) return "FAIL the release key accepted a throwaway signature";
                if (PublicKey.Modulus.Length != 384) return "FAIL release key is not RSA 3072";
                return "PASS release signatures";
            }
            catch (Exception e) { return "FAIL " + e.GetType().Name + ": " + e.Message; }
        }
    }
}
