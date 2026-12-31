using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace F2U
{
    internal static class TextCache
    {
        internal const string DefaultDirectory = "UserSettings/RoundtripPending";
        static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        internal static string PathFor(string directory, string key) => directory + "/" + key + ".txt";

        internal static void Flush(ref string key, string content)
        {
            if (content != null && string.IsNullOrEmpty(key)) key = Store(DefaultDirectory, content);
        }

        internal static string Store(string directory, string content) => StoreBytes(directory, Utf8NoBom.GetBytes(content ?? ""));

        internal static string StoreBytes(string directory, byte[] bytes)
        {
            if (bytes == null) return null;
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes);
                var key = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                var file = PathFor(directory, key);
                if (!File.Exists(file))
                {
                    Directory.CreateDirectory(directory);
                    var tmp = Path.Combine(directory, key + "." + Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllBytes(tmp, bytes);
                    try
                    {
                        if (!File.Exists(file)) File.Move(tmp, file);
                    }
                    catch (IOException)
                    {
                        if (!File.Exists(file)) throw;
                    }
                    finally
                    {
                        if (File.Exists(tmp)) File.Delete(tmp);
                    }
                }
                return key;
            }
        }

        internal static bool TryRead(string directory, string key, out string text)
        {
            text = null;
            var file = PathFor(directory, key);
            if (!File.Exists(file)) return false;
            text = Utf8NoBom.GetString(File.ReadAllBytes(file));
            return true;
        }

        internal static string Read(string key, string description) => Read(DefaultDirectory, key, description);

        internal static string Read(string directory, string key, string description)
        {
            if (string.IsNullOrEmpty(key)) return null;
            string text;
            if (!TryRead(directory, key, out text))
                throw new InvalidOperationException("Cached text for " + description + " is missing from " + PathFor(directory, key));
            return text;
        }
    }
}
