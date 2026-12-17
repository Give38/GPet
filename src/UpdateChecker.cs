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
        private const string AppAssetPrefix = "GPetSetup-";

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
            string left = string.IsNullOrEmpty(candidate) ? "" : candidate.TrimStart('v', 'V');
            string right = string.IsNullOrEmpty(current) ? "" : current.TrimStart('v', 'V');
            string[] leftParts = left.Split('.');
            string[] rightParts = right.Split('.');
            int count = Math.Max(leftParts.Length, rightParts.Length);

            for (int i = 0; i < count; i++)
            {
                int a = 0;
                int b = 0;
                string leftSuffix = "";
                string rightSuffix = "";
                if (i < leftParts.Length)
                    ParsePart(leftParts[i], out a, out leftSuffix);
                if (i < rightParts.Length)
                    ParsePart(rightParts[i], out b, out rightSuffix);
                if (a != b)
                    return a > b;

                int suffixCompare = CompareSuffix(leftSuffix, rightSuffix);
                if (suffixCompare != 0)
                    return suffixCompare > 0;
            }
            return false;
        }

        private static void ParsePart(string part, out int number, out string suffix)
        {
            number = 0;
            suffix = "";
            if (string.IsNullOrEmpty(part))
                return;

            int i = 0;
            while (i < part.Length && part[i] >= '0' && part[i] <= '9')
            {
                int digit = part[i] - '0';
                if (number <= (int.MaxValue - digit) / 10)
                    number = number * 10 + digit;
                i++;
            }
            if (i < part.Length)
                suffix = part.Substring(i).Trim().ToLowerInvariant();
        }

        private static int CompareSuffix(string left, string right)
        {
            if (string.Equals(left, right, StringComparison.Ordinal))
                return 0;
            // 0.3.1a — исправление после 0.3.1, поэтому буквенный суффикс
            // считается новее версии без суффикса.
            if (string.IsNullOrEmpty(left))
                return -1;
            if (string.IsNullOrEmpty(right))
                return 1;
            return string.CompareOrdinal(left, right);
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

        public static void ApplyAndRestart(string setupFile, string currentExe)
        {
            string dir = Path.GetDirectoryName(currentExe);
            string script = Path.Combine(Path.GetTempPath(), "gpet-update.cmd");

            // Пути передаём аргументами, а не вписываем в cmd-файл:
            // иначе кириллица в имени пользователя/папки ломает установку.
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("ping 127.0.0.1 -n 3 > nul");
            sb.AppendLine("\"%~1\" /silent /dir=\"%~3\"");
            sb.AppendLine("start \"\" \"%~2\"");
            sb.AppendLine("del \"%~1\" >nul 2>&1");
            sb.AppendLine("del \"%~f0\"");

            File.WriteAllText(script, sb.ToString(), Encoding.ASCII);

            ProcessStartInfo info = new ProcessStartInfo("cmd.exe",
                "/c \"\"" + script + "\" \"" + setupFile + "\" \"" +
                currentExe + "\" \"" + dir + "\"\"");
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(info);
        }
    }
}
