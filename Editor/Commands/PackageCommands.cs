using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace UnityMcpPro
{
    public class PackageCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("list_packages", ListPackages);
            router.Register("add_package", AddPackage);
            router.Register("remove_package", RemovePackage);
            router.Register("search_packages", SearchPackages);
            router.Register("list_asset_store_cache", ListAssetStoreCache);
            router.Register("import_unitypackage", ImportUnityPackage);
            // Register runs again with every Restart Connection.
            AssetDatabase.importPackageFailed -= LogFailedImport;
            AssetDatabase.importPackageFailed += LogFailedImport;
        }

        private static void LogFailedImport(string name, string error) => Debug.LogError($"[MCP] The import of {name} failed: {error}");

        /// <summary>
        /// Goes through the files of a .unitypackage (a gzipped tar with guid/pathname and guid/asset).
        /// Calls `each` with the path in the project it goes to, and whether other content and
        /// other import settings (its .meta file) are there now.
        /// </summary>
        public static void ReadPackage(string packagePath, Func<string, string> pathOfGuid, string projectRoot, Action<string, bool, bool> each)
        {
            var settings = new Dictionary<string, string>();
            var names = new Dictionary<string, string>();
            var hashes = new Dictionary<string, string>();
            using (var md5 = System.Security.Cryptography.MD5.Create())
            using (var stream = new System.IO.Compression.GZipStream(File.OpenRead(packagePath), System.IO.Compression.CompressionMode.Decompress))
            {
                var header = new byte[512];
                while (true)
                {
                    int filled = Fill(stream, header, 512);
                    if (filled > 0 && filled < 512) throw new InvalidDataException("it ends too early");
                    if (filled == 0 || header[0] == 0) break;
                    string name = System.Text.Encoding.UTF8.GetString(header, 0, 100).TrimEnd('\0');
                    long size = Convert.ToInt64(System.Text.Encoding.ASCII.GetString(header, 124, 11).Trim('\0', ' '), 8);
                    var parts = (name.StartsWith("./") ? name.Substring(2) : name).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    string guid = parts.Length == 2 ? parts[0] : null;
                    using (var content = new Part(stream, size))
                    {
                        if (guid != null && parts[1] == "pathname")
                            names[guid] = new StreamReader(content).ReadLine()?.Trim();
                        else if (guid != null && parts[1] == "asset")
                            hashes[guid] = BitConverter.ToString(md5.ComputeHash(content));
                        else if (guid != null && parts[1] == "asset.meta")
                            settings[guid] = SettingsOf(new StreamReader(content).ReadToEnd());
                        content.CopyTo(Stream.Null);
                    }
                    int padding = (int)((512 - size % 512) % 512);
                    if (Fill(stream, header, padding) != padding) throw new InvalidDataException("it ends too early");
                }
                foreach (var asset in names)
                {
                    // Unity goes by the GUID: a file that was moved is overwritten where it is now.
                    string there = pathOfGuid(asset.Key);
                    string target = string.IsNullOrEmpty(there) ? asset.Value : there;
                    string file = Path.Combine(projectRoot, target);
                    bool differs = false;
                    if (hashes.TryGetValue(asset.Key, out var hash) && File.Exists(file))
                        using (var now = File.OpenRead(file)) differs = BitConverter.ToString(md5.ComputeHash(now)) != hash;
                    bool set = settings.TryGetValue(asset.Key, out var meta) && File.Exists(file) && File.Exists(file + ".meta") &&
                        SettingsOf(File.ReadAllText(file + ".meta")) != meta;
                    each(target, differs, set);
                }
            }
        }

        /// <summary>What a .meta file says about the import, without the line ends and the GUID.</summary>
        private static string SettingsOf(string meta)
            => string.Join("\n", meta.Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length > 0 && !line.StartsWith("guid:")));

        private static int Fill(Stream stream, byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n == 0) break;
                read += n;
            }
            return read;
        }

        /// <summary>The next `length` bytes of a stream that can't seek.</summary>
        private class Part : Stream
        {
            private readonly Stream _inner;
            private long _left;
            public Part(Stream inner, long length) { _inner = inner; _left = length; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_left == 0) return 0;
                int n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
                if (n == 0) throw new InvalidDataException("it ends too early");
                _left -= n;
                return n;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static object ListPackages(Dictionary<string, object> p)
        {
            var request = Client.List(true);
            WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                throw new Exception($"Failed to list packages: {request.Error?.message}");

            var packages = new List<object>();
            foreach (var pkg in request.Result)
            {
                packages.Add(new Dictionary<string, object>
                {
                    { "name", pkg.name },
                    { "version", pkg.version },
                    { "displayName", pkg.displayName },
                    { "description", pkg.description ?? "" },
                    { "source", pkg.source.ToString() }
                });
            }

            return new Dictionary<string, object>
            {
                { "count", packages.Count },
                { "packages", packages }
            };
        }

        private static object AddPackage(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_package");
            string identifier = GetStringParam(p, "identifier");
            if (string.IsNullOrEmpty(identifier))
                throw new ArgumentException("identifier is required (e.g. 'com.unity.textmeshpro' or 'com.unity.textmeshpro@3.0.6')");

            var request = Client.Add(identifier);
            WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                throw new Exception($"Failed to add package: {request.Error?.message}");

            var pkg = request.Result;
            return new Dictionary<string, object>
            {
                { "success", true },
                { "name", pkg.name },
                { "version", pkg.version },
                { "displayName", pkg.displayName }
            };
        }

        private static object RemovePackage(Dictionary<string, object> p)
        {
            ThrowIfPlaying("remove_package");
            string packageName = GetStringParam(p, "name");
            if (string.IsNullOrEmpty(packageName))
                throw new ArgumentException("name is required (e.g. 'com.unity.textmeshpro')");

            var request = Client.Remove(packageName);
            WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                throw new Exception($"Failed to remove package: {request.Error?.message}");

            return Success($"Removed package: {packageName}");
        }

        private static object SearchPackages(Dictionary<string, object> p)
        {
            string query = GetStringParam(p, "query");

            SearchRequest request;
            if (string.IsNullOrEmpty(query))
                request = Client.SearchAll();
            else
                request = Client.Search(query);

            WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                throw new Exception($"Search failed: {request.Error?.message}");

            var packages = new List<object>();
            foreach (var pkg in request.Result)
            {
                packages.Add(new Dictionary<string, object>
                {
                    { "name", pkg.name },
                    { "version", pkg.versions.latest },
                    { "displayName", pkg.displayName },
                    { "description", pkg.description ?? "" }
                });
            }

            return new Dictionary<string, object>
            {
                { "count", packages.Count },
                { "packages", packages }
            };
        }

        private static object ListAssetStoreCache(Dictionary<string, object> p)
        {
            string filter = GetStringParam(p, "filter", "");

            // Asset Store cache locations
            string cachePath;
            if (Application.platform == RuntimePlatform.WindowsEditor)
                cachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Unity", "Asset Store-5.x");
            else
                cachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "Library", "Unity", "Asset Store-5.x");

            if (!Directory.Exists(cachePath))
                return new Dictionary<string, object>
                {
                    { "count", 0 },
                    { "cachePath", cachePath },
                    { "packages", new List<object>() },
                    { "message", "Asset Store cache directory not found" }
                };

            var files = Directory.GetFiles(cachePath, "*.unitypackage", SearchOption.AllDirectories);
            var packages = new List<object>();

            foreach (var file in files)
            {
                var info = new FileInfo(file);
                string relativePath = file.Substring(cachePath.Length + 1);

                if (!string.IsNullOrEmpty(filter) &&
                    !relativePath.ToLowerInvariant().Contains(filter.ToLowerInvariant()))
                    continue;

                packages.Add(new Dictionary<string, object>
                {
                    { "path", file },
                    { "relativePath", relativePath },
                    { "name", Path.GetFileNameWithoutExtension(file) },
                    { "sizeMB", Math.Round(info.Length / 1048576.0, 2) },
                    { "lastModified", info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") }
                });
            }

            // Sort by last modified descending
            packages.Sort((a, b) =>
            {
                var aDate = ((Dictionary<string, object>)a)["lastModified"].ToString();
                var bDate = ((Dictionary<string, object>)b)["lastModified"].ToString();
                return string.Compare(bDate, aDate, StringComparison.Ordinal);
            });

            return new Dictionary<string, object>
            {
                { "count", packages.Count },
                { "cachePath", cachePath },
                { "packages", packages }
            };
        }

        private static object ImportUnityPackage(Dictionary<string, object> p)
        {
            ThrowIfPlaying("import_unitypackage");
            string packagePath = GetStringParam(p, "path");
            if (string.IsNullOrEmpty(packagePath))
                throw new ArgumentException("path is required (full path to .unitypackage file)");

            if (!File.Exists(packagePath))
                throw new FileNotFoundException($"Package file not found: {packagePath}");

            int files = 0;
            var overwritten = new List<string>();
            var otherSettings = new List<string>();
            try
            {
                ReadPackage(packagePath, AssetDatabase.GUIDToAssetPath, ProjectRoot, (target, differs, set) =>
                {
                    files++;
                    if (set) otherSettings.Add(target);
                    if (differs) overwritten.Add(target);
                });
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is FormatException || ex is IOException || ex is ArgumentException)
            {
                throw new ArgumentException($"{Path.GetFileName(packagePath)} is not a .unitypackage, or it is damaged ({ex.Message}); nothing was imported");
            }
            if (files == 0)
                throw new ArgumentException($"{Path.GetFileName(packagePath)} has no assets in it (is it a .unitypackage?); nothing was imported");

#if UNITY_6000_6_OR_NEWER
            UnityEditor.AssetPackage.Package.Import(packagePath, false);
#else
            AssetDatabase.ImportPackage(packagePath, false);
#endif

            var result = new Dictionary<string, object>
            {
                { "success", true },
                // Unity does the import after this command has returned.
                { "status", "started" },
                { "message", $"The import of {Path.GetFileName(packagePath)} has started and goes on after this answer. If it fails, get_console_logs has an error with [MCP] in front." },
                { "path", packagePath },
                { "assetCount", files }
            };
            var warnings = new List<string>();
            if (overwritten.Count > 0)
            {
                result["overwritten"] = overwritten.Take(100).ToList();
                warnings.Add($"{overwritten.Count} files that are in the project with other content are replaced by those of the package, and Undo does not bring them back.");
            }
            if (otherSettings.Count > 0)
            {
                result["settings_replaced"] = otherSettings.Take(100).ToList();
                warnings.Add($"The import settings of {otherSettings.Count} files differ from those in the package and are replaced too.");
            }
            if (warnings.Count > 0) result["warning"] = string.Join(" ", warnings);
            return result;
        }

        private static void WaitForRequest(Request request)
        {
            int maxIterations = 3000; // ~30 seconds at 10ms intervals
            int iterations = 0;
            while (!request.IsCompleted && iterations < maxIterations)
            {
                System.Threading.Thread.Sleep(10);
                iterations++;
            }

            if (!request.IsCompleted)
                throw new TimeoutException("Package manager request timed out after 30 seconds");
        }
    }
}
