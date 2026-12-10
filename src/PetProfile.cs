using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace TaskbarCompanion
{
    sealed class AnimClip
    {
        public string Name;
        public int Line;
        public int Count;
        public double DurationMs;
    }

    sealed class ProfileEntry
    {
        public string JsonPath;
        public string Name;
    }

    sealed class PetProfile
    {
        public string Dir;
        public string FileName;
        public string JsonPath;
        public string SpritePath;
        public string Name;
        public int FrameWidth;
        public int FrameHeight;
        public Bitmap Sheet;
        public Dictionary<string, AnimClip> Clips =
            new Dictionary<string, AnimClip>(StringComparer.OrdinalIgnoreCase);

        public static PetProfile Load(string pathOrFile, string preferred)
        {
            string jsonPath;
            if (File.Exists(pathOrFile) &&
                pathOrFile.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                jsonPath = Path.GetFullPath(pathOrFile);
            }
            else if (Directory.Exists(pathOrFile))
            {
                jsonPath = PickJson(Path.GetFullPath(pathOrFile), preferred);
            }
            else
            {
                throw new FileNotFoundException(
                    "Не найдена папка моделей:\r\n" + pathOrFile +
                    "\r\n\r\nПоложите файлы модели (*.json и *.png) в эту папку.");
            }
            return LoadFile(jsonPath);
        }

        public static PetProfile LoadFile(string jsonPath)
        {
            Dictionary<string, object> root = JsonUtil.ParseObject(JsonUtil.ReadTextSmart(jsonPath));
            if (root == null)
                throw new InvalidDataException("Некорректный JSON профиля: " + jsonPath);

            PetProfile profile = new PetProfile();
            profile.Dir = Path.GetDirectoryName(jsonPath);
            profile.FileName = Path.GetFileName(jsonPath);
            profile.JsonPath = jsonPath;
            profile.Name = JsonUtil.GetString(root, "name");
            if (string.IsNullOrEmpty(profile.Name))
                profile.Name = Path.GetFileNameWithoutExtension(jsonPath);

            int frameWidth = JsonUtil.GetInt(root, "width", 128);
            int frameHeight = JsonUtil.GetInt(root, "height", 128);
            if (frameWidth <= 0) frameWidth = 128;
            if (frameHeight <= 0) frameHeight = 128;

            string sprite = ResolveSpritePath(root, jsonPath);
            profile.SpritePath = sprite;

            using (Bitmap source = new Bitmap(sprite))
            {
                if (frameWidth > source.Width || frameHeight > source.Height)
                    throw new InvalidDataException(
                        "Размер кадра в JSON больше, чем PNG-спрайтшит:\r\n" + sprite);

                profile.FrameWidth = frameWidth;
                profile.FrameHeight = frameHeight;
                profile.Sheet = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(profile.Sheet))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(source, 0, 0);
                }
            }

            ParseClips(profile, root);
            if (profile.Clips.Count == 0)
                throw new InvalidDataException(
                    "В профиле нет ни одной корректной анимации:\r\n" + jsonPath);
            if (profile.Get("stand") == null)
                throw new InvalidDataException(
                    "В профиле не нашлась анимация stand:\r\n" + jsonPath);
            return profile;
        }

        public static List<ProfileEntry> Discover(string dir)
        {
            List<ProfileEntry> list = new List<ProfileEntry>();
            if (!Directory.Exists(dir))
                return list;

            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "*.json");
            }
            catch
            {
                return list;
            }

            for (int i = 0; i < files.Length; i++)
            {
                try
                {
                    Dictionary<string, object> root =
                        JsonUtil.ParseObject(JsonUtil.ReadTextSmart(files[i]));
                    if (root == null)
                        continue;
                    string name = JsonUtil.GetString(root, "name");
                    if (string.IsNullOrEmpty(name))
                        name = Path.GetFileNameWithoutExtension(files[i]);
                    ProfileEntry entry = new ProfileEntry();
                    entry.JsonPath = files[i];
                    entry.Name = name;
                    list.Add(entry);
                }
                catch
                {
                    // Битый профиль просто не попадает в меню.
                }
            }

            list.Sort(delegate (ProfileEntry a, ProfileEntry b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        public AnimClip Get(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;

            string[] chain;
            if (string.Equals(name, "stand", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "stand", "sit", "walk", "crawl", "climb", "fall" };
            else if (string.Equals(name, "walk", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "walk", "stand" };
            else if (string.Equals(name, "sit", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "sit", "stand" };
            else if (string.Equals(name, "greet", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "greet", "sit", "stand" };
            else if (string.Equals(name, "climb", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "climb", "walk", "stand" };
            else if (string.Equals(name, "crawl", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "crawl", "climb", "walk", "stand" };
            else if (string.Equals(name, "fall", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "fall", "stand" };
            else if (string.Equals(name, "drag", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "drag", "stand" };
            else
                chain = new string[] { name, "stand" };

            for (int i = 0; i < chain.Length; i++)
            {
                AnimClip clip;
                if (Clips.TryGetValue(chain[i], out clip))
                    return clip;
            }

            foreach (KeyValuePair<string, AnimClip> pair in Clips)
                return pair.Value;
            return null;
        }

        private static string PickJson(string dir, string preferred)
        {
            string[] files = Directory.GetFiles(dir, "*.json");
            if (files.Length == 0)
                throw new FileNotFoundException(
                    "В папке моделей нет ни одного профиля (*.json):\r\n" + dir +
                    "\r\n\r\nПоложите файлы модели (*.json и *.png) в эту папку.");

            if (!string.IsNullOrEmpty(preferred))
            {
                string pref = preferred.Trim();
                string prefFile = pref.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    ? pref : pref + ".json";
                for (int i = 0; i < files.Length; i++)
                {
                    if (string.Equals(Path.GetFileName(files[i]), prefFile,
                            StringComparison.OrdinalIgnoreCase))
                        return files[i];
                }
                for (int i = 0; i < files.Length; i++)
                {
                    try
                    {
                        Dictionary<string, object> root =
                            JsonUtil.ParseObject(JsonUtil.ReadTextSmart(files[i]));
                        if (root != null && string.Equals(JsonUtil.GetString(root, "name"),
                                pref, StringComparison.OrdinalIgnoreCase))
                            return files[i];
                    }
                    catch
                    {
                    }
                }
            }

            for (int i = 0; i < files.Length; i++)
            {
                if (string.Equals(Path.GetFileName(files[i]), "Yoimiya-ys.json",
                        StringComparison.OrdinalIgnoreCase))
                    return files[i];
            }
            return files[0];
        }

        private static string ResolveSpritePath(Dictionary<string, object> root, string jsonPath)
        {
            string dir = Path.GetDirectoryName(jsonPath);
            string img = JsonUtil.GetString(root, "img");

            if (!string.IsNullOrEmpty(img))
            {
                string candidate = Path.Combine(dir, img);
                if (File.Exists(candidate))
                    return candidate;

                candidate = Path.Combine(dir,
                    img.Replace('/', Path.DirectorySeparatorChar)
                       .Replace('\\', Path.DirectorySeparatorChar));
                if (File.Exists(candidate))
                    return candidate;
            }

            string byJsonName = Path.Combine(dir,
                Path.GetFileNameWithoutExtension(jsonPath) + ".png");
            if (File.Exists(byJsonName))
                return byJsonName;

            string[] pngs = Directory.GetFiles(dir, "*.png");
            if (pngs.Length == 1)
                return pngs[0];

            throw new FileNotFoundException(
                "Не найден PNG-спрайтшит для профиля:\r\n" + jsonPath);
        }

        private static void ParseClips(PetProfile profile, Dictionary<string, object> root)
        {
            Dictionary<string, object> animePos = JsonUtil.AsDict(JsonUtil.Get(root, "animePos"));
            if (animePos == null)
                return;

            int rows = profile.Sheet.Height / profile.FrameHeight;
            int columns = profile.Sheet.Width / profile.FrameWidth;

            foreach (KeyValuePair<string, object> pair in animePos)
            {
                Dictionary<string, object> data = JsonUtil.AsDict(pair.Value);
                if (data == null)
                    continue;

                int line = JsonUtil.GetInt(data, "line", 0);
                int count = JsonUtil.GetInt(data, "count", 0);
                if (line < 1 || line > rows || count < 1)
                    continue;
                if (count > columns)
                    count = columns;

                AnimClip clip = new AnimClip();
                clip.Name = pair.Key;
                clip.Line = line;
                clip.Count = count;
                if (string.Equals(pair.Key, "fall", StringComparison.OrdinalIgnoreCase))
                    clip.DurationMs = Math.Max(120.0, count * 60.0);
                else
                    clip.DurationMs = 1000.0;

                profile.Clips[pair.Key] = clip;
            }
        }
    }
}
