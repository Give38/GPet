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
            "https://github.com/Give38/GPet/releases/latest";
        private const string DownloadUrlPrefix =
            "https://github.com/Give38/GPet/releases/download/";
        private const string AppAssetPrefix = "GPetSetup-";

        public static UpdateInfo FindLatest()
        {
            PrepareTls();

            // Страницу последнего релиза берём обычным редиректом с github.com,
            // а не через api.github.com: у анонимного API лимит 60 запросов
            // в час на IP, и проверка обновлений начинала падать с 403.
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(
                LatestReleaseUrl);
            request.UserAgent = "GivePet-Updater";
            request.Accept = "text/html,application/xhtml+xml";
            request.Method = "HEAD";
            request.AllowAutoRedirect = false;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;

            string location = null;
            try
            {
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    location = response.Headers["Location"];
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response == null || (int)response.StatusCode < 300 ||
                    (int)response.StatusCode >= 400)
                    throw;
                using (response)
                    location = response.Headers["Location"];
            }

            string version = ParseVersionFromLocation(location);
            if (string.IsNullOrEmpty(version))
                throw new InvalidDataException(
                    "Не удалось определить последнюю версию.");

            UpdateInfo info = new UpdateInfo();
            info.Version = version;
            info.Size = 0;
            info.DownloadUrl = DownloadUrlPrefix + "v" + version + "/" +
                AppAssetPrefix + version + ".exe";
            return info;
        }

        private static string ParseVersionFromLocation(string location)
        {
            if (string.IsNullOrEmpty(location))
                return "";
            const string marker = "/releases/tag/";
            int index = location.IndexOf(marker,
                StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return "";
            string tag = location.Substring(index + marker.Length);
            int cut = tag.IndexOfAny(new char[] { '?', '#' });
            if (cut >= 0)
                tag = tag.Substring(0, cut);
            tag = tag.Trim().Trim('/');
            try
            {
                tag = Uri.UnescapeDataString(tag);
            }
            catch
            {
            }
            if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                tag = tag.Substring(1);
            return tag.Trim();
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
