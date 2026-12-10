using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;

namespace TaskbarCompanion
{
    sealed class UpdateInfo
    {
        public string Version = "";
        public string DownloadUrl = "";
        public long Size;
    }

    static class UpdateChecker
    {
        private const string LatestReleaseUrl =
            "https://api.github.com/repos/Give38/GPet/releases/latest";
        private const string AppAssetPrefix = "GPet-";

        public static UpdateInfo FindLatest()
        {
            PrepareTls();

            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(
                LatestReleaseUrl);
            request.UserAgent = "GivePet-Updater";
            request.Accept = "application/vnd.github+json";
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;

            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            using (Stream stream = response.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream))
            {
                string json = reader.ReadToEnd();
                Dictionary<string, object> root = JsonUtil.ParseObject(json);
                if (root == null)
                    return null;

                string tag = JsonUtil.GetString(root, "tag_name");
                string version = tag.TrimStart('v', 'V');
                if (string.IsNullOrEmpty(version))
                    return null;

                UpdateInfo info = new UpdateInfo();
                info.Version = version;

                object[] assets = JsonUtil.Get(root, "assets") as object[];
                if (assets != null)
                {
                    for (int i = 0; i < assets.Length; i++)
                    {
                        Dictionary<string, object> asset =
                            assets[i] as Dictionary<string, object>;
                        if (asset == null)
                            continue;

                        string name = JsonUtil.GetString(asset, "name");
                        if (name.StartsWith(AppAssetPrefix,
                                StringComparison.OrdinalIgnoreCase) &&
                            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            info.DownloadUrl = JsonUtil.GetString(asset,
                                "browser_download_url");
                            info.Size = JsonUtil.GetInt(asset, "size", 0);
                            break;
                        }
                    }
                }

                return info;
            }
        }

        private static void PrepareTls()
        {
            try
            {
                // GitHub требует TLS 1.2, а в .NET по умолчанию может быть старее.
                ServicePointManager.SecurityProtocol =
                    (SecurityProtocolType)3072;
            }
            catch
            {
            }
        }

        public static bool IsNewer(string candidate, string current)
        {
            int[] left = ParseVersion(candidate);
            int[] right = ParseVersion(current);
            int count = Math.Max(left.Length, right.Length);

            for (int i = 0; i < count; i++)
            {
                int a = i < left.Length ? left[i] : 0;
                int b = i < right.Length ? right[i] : 0;
                if (a != b)
                    return a > b;
            }
            return false;
        }

        private static int[] ParseVersion(string version)
        {
            if (string.IsNullOrEmpty(version))
                return new int[0];

            string[] parts = version.TrimStart('v', 'V').Split('.');
            List<int> numbers = new List<int>();
            for (int i = 0; i < parts.Length; i++)
            {
                int value;
                if (!int.TryParse(parts[i], out value))
                    break;
                numbers.Add(value);
            }
            return numbers.ToArray();
        }

        public static string Download(UpdateInfo info)
        {
            PrepareTls();

            if (string.IsNullOrEmpty(info.DownloadUrl))
                throw new InvalidOperationException(
                    "В релизе нет файла обновления.");

            string path = Path.Combine(Path.GetTempPath(),
                "GPet-update-" + info.Version + ".exe");

            using (WebClient client = new WebClient())
            {
                client.Headers.Add("User-Agent", "GivePet-Updater");
                client.DownloadFile(info.DownloadUrl, path);
            }

            long length = new FileInfo(path).Length;
            if (info.Size > 0 && length != info.Size)
                throw new InvalidDataException(
                    "Размер загруженного файла не совпал.");

            return path;
        }

        public static void ApplyAndRestart(string newFile, string currentFile)
        {
            string script = Path.Combine(Path.GetTempPath(), "gpet-update.cmd");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("ping 127.0.0.1 -n 3 > nul");
            sb.AppendLine("set tries=0");
            sb.AppendLine(":retry");
            sb.AppendLine("copy /y \"" + newFile + "\" \"" + currentFile +
                "\" >nul 2>&1");
            sb.AppendLine("if not errorlevel 1 goto start");
            sb.AppendLine("set /a tries+=1");
            sb.AppendLine("if %tries% GEQ 20 goto start");
            sb.AppendLine("ping 127.0.0.1 -n 2 >nul");
            sb.AppendLine("goto retry");
            sb.AppendLine(":start");
            sb.AppendLine("start \"\" \"" + currentFile + "\"");
            sb.AppendLine("del \"" + newFile + "\" >nul 2>&1");
            sb.AppendLine("del \"%~f0\"");

            File.WriteAllText(script, sb.ToString(), Encoding.Default);

            ProcessStartInfo info = new ProcessStartInfo("cmd.exe",
                "/c \"" + script + "\"");
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(info);
        }
    }
}
