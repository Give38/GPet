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
        // Длительности отдельных кадров (модели Shimeji); null — равномерные.
        public double[] FrameMs;

        public int FrameAt(double elapsedMs, bool loop)
        {
            if (Count < 1)
                return 0;
            if (FrameMs == null || FrameMs.Length != Count)
            {
                double duration = DurationMs > 1 ? DurationMs : Count * 100.0;
                double pos = elapsedMs * Count / duration;
                if (loop)
                {
                    int f = ((int)Math.Floor(pos)) % Count;
                    if (f < 0) f += Count;
                    return f;
                }
                int n = (int)Math.Floor(pos);
                if (n < 0) n = 0;
                if (n >= Count) n = Count - 1;
                return n;
            }

            double total = 0;
            for (int i = 0; i < Count; i++)
                total += FrameMs[i] > 0 ? FrameMs[i] : 1.0;
            if (total <= 0)
                return 0;
            if (elapsedMs < 0)
                elapsedMs = 0;
            double t = loop ? elapsedMs % total : Math.Min(elapsedMs, total - 0.0001);
            double acc = 0;
            for (int i = 0; i < Count; i++)
            {
                double d = FrameMs[i] > 0 ? FrameMs[i] : 1.0;
                if (t < acc + d)
                    return i;
                acc += d;
            }
            return Count - 1;
        }

        // Длительность кадров приземления (все кадры, кроме первого — полёта).
        public double LandingDurationMs(double fallbackMs)
        {
            if (Count < 2)
                return 0.0;
            if (FrameMs != null && FrameMs.Length == Count)
            {
                double total = 0.0;
                for (int i = 1; i < Count; i++)
                    total += FrameMs[i] > 0 ? FrameMs[i] : fallbackMs;
                return total;
            }
            return (Count - 1) * fallbackMs;
        }

        // Кадр приземления по прошедшему времени (индекс от 1).
        public int LandingFrameAt(double elapsedMs, double fallbackMs)
        {
            if (Count < 2)
                return 0;
            if (elapsedMs < 0)
                elapsedMs = 0;
            if (FrameMs != null && FrameMs.Length == Count)
            {
                double acc = 0.0;
                for (int i = 1; i < Count; i++)
                {
                    double d = FrameMs[i] > 0 ? FrameMs[i] : fallbackMs;
                    if (elapsedMs < acc + d)
                        return i;
                    acc += d;
                }
                return Count - 1;
            }
            int frame = 1 + (int)Math.Floor(elapsedMs / fallbackMs);
            if (frame >= Count)
                frame = Count - 1;
            return frame;
        }
    }

    sealed class ProfileEntry
    {
        public string JsonPath;
        public string Name;
    }

    sealed class PetProfile
    {
        // Папка, в которой лежат все модели (обычно dist\models).
        public string RootDir;
        // Папка с файлами самой модели (для DPet совпадает с RootDir).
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
            string full = Path.GetFullPath(pathOrFile);
            if (File.Exists(full))
                return LoadEntry(full, null);

            if (!Directory.Exists(full))
            {
                throw new FileNotFoundException(
                    "Не найдена папка моделей:\r\n" + pathOrFile +
                    "\r\n\r\nПоложите в неё модели DPet (*.json и *.png) или " +
                    "Shimeji (папку/архив .zip с conf/actions.xml или manifest.json).");
            }

            string directName, directDescriptor, directKind;
            if (ShimejiLoader.TryDetectFolder(full, out directName,
                    out directDescriptor, out directKind))
            {
                return LoadEntry(directDescriptor, full);
            }

            // Сначала ищем модель Shimeji (папку или архив) по имени,
            // сохранённому в config.Pet: это может быть название модели
            // или имя файла/папки.
            if (!string.IsNullOrEmpty(preferred))
            {
                string pref = preferred.Trim();
                string candidate = Path.Combine(full, pref);
                if (Directory.Exists(candidate))
                {
                    string candName, candDescriptor, candKind;
                    if (ShimejiLoader.TryDetectFolder(candidate, out candName,
                            out candDescriptor, out candKind))
                        return LoadEntry(candDescriptor, full);
                }
                if (File.Exists(candidate))
                {
                    string ext = Path.GetExtension(candidate).ToLowerInvariant();
                    if (ext == ".zip" || ext == ".shimeji")
                        return ShimejiLoader.LoadZip(candidate, full,
                            Path.GetFileName(candidate));
                    if (ext == ".json" &&
                        ShimejiLoader.IsBundleManifest(candidate))
                    {
                        string modelDir = Path.GetDirectoryName(candidate);
                        return ShimejiLoader.LoadBundleFolder(modelDir,
                            candidate, full, Path.GetFileName(modelDir));
                    }
                }

                List<ProfileEntry> byPref = Discover(full);
                for (int i = 0; i < byPref.Count; i++)
                {
                    string entryFile = Path.GetFileName(byPref[i].JsonPath);
                    string entryStem = Path.GetFileNameWithoutExtension(entryFile);
                    if (string.Equals(byPref[i].Name, pref,
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entryFile, pref,
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entryStem, pref,
                            StringComparison.OrdinalIgnoreCase))
                        return LoadEntry(byPref[i].JsonPath, full);
                }
            }

            string[] jsonFiles = null;
            try
            {
                jsonFiles = Directory.GetFiles(full, "*.json");
            }
            catch
            {
            }
            if (jsonFiles != null && jsonFiles.Length > 0)
            {
                // Обычная папка с DPet-моделями (top-level *.json).
                List<string> dpetFiles = new List<string>();
                for (int i = 0; i < jsonFiles.Length; i++)
                {
                    string fname = Path.GetFileName(jsonFiles[i]);
                    if (string.Equals(fname, "manifest.json",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fname, "animation.json",
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    dpetFiles.Add(jsonFiles[i]);
                }
                if (dpetFiles.Count > 0)
                {
                    string jsonPath = PickJson(full, preferred);
                    PetProfile p = LoadFile(jsonPath);
                    p.RootDir = full;
                    return p;
                }
            }

            List<ProfileEntry> entries = Discover(full);
            if (entries.Count > 0)
            {
                ProfileEntry chosen = entries[0];
                if (!string.IsNullOrEmpty(preferred))
                {
                    string pref = preferred.Trim();
                    for (int i = 0; i < entries.Count; i++)
                    {
                        if (string.Equals(entries[i].Name, pref,
                                StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(Path.GetFileName(entries[i].JsonPath),
                                pref, StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = entries[i];
                            break;
                        }
                    }
                }
                return LoadEntry(chosen.JsonPath, full);
            }

            throw new FileNotFoundException(
                "В папке моделей не найдено ни одной модели:\r\n" + full +
                "\r\n\r\nПоложите модель DPet (*.json и *.png) или Shimeji " +
                "(папку/архив .zip с conf/actions.xml или manifest.json).");
        }

        private static PetProfile LoadEntry(string descriptor, string rootDir)
        {
            string full = Path.GetFullPath(descriptor);
            string ext = Path.GetExtension(full).ToLowerInvariant();
            if (ext == ".zip" || ext == ".shimeji")
                return ShimejiLoader.LoadZip(full,
                    rootDir ?? Path.GetDirectoryName(full),
                    Path.GetFileName(full));

            if (string.Equals(Path.GetFileName(full), "actions.xml",
                    StringComparison.OrdinalIgnoreCase))
            {
                string modelDir = ShimejiLoader.ClassicModelDir(full);
                return ShimejiLoader.LoadClassicFolder(modelDir, full,
                    rootDir ?? Path.GetDirectoryName(modelDir),
                    Path.GetFileName(modelDir));
            }

            if (ext == ".json")
            {
                if (ShimejiLoader.IsBundleManifest(full))
                {
                    string modelDir = Path.GetDirectoryName(full);
                    return ShimejiLoader.LoadBundleFolder(modelDir, full,
                        rootDir ?? Path.GetDirectoryName(modelDir),
                        Path.GetFileName(modelDir));
                }
                PetProfile profile = LoadFile(full);
                profile.RootDir = rootDir ?? profile.Dir;
                return profile;
            }

            throw new InvalidDataException(
                "Неизвестный формат модели:\r\n" + full);
        }

        public static PetProfile LoadFile(string jsonPath)
        {
            Dictionary<string, object> root = JsonUtil.ParseObject(JsonUtil.ReadTextSmart(jsonPath));
            if (root == null)
                throw new InvalidDataException("Некорректный JSON профиля: " + jsonPath);

            PetProfile profile = new PetProfile();
            profile.Dir = Path.GetDirectoryName(jsonPath);
            profile.RootDir = profile.Dir;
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

            // Сама папка может быть папкой модели Shimeji.
            string ownName, ownDescriptor, ownKind;
            if (ShimejiLoader.TryDetectFolder(dir, out ownName,
                    out ownDescriptor, out ownKind))
                AddEntry(list, ownDescriptor, ownName);

            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "*.json");
            }
            catch
            {
                files = new string[0];
            }

            for (int i = 0; i < files.Length; i++)
            {
                try
                {
                    Dictionary<string, object> root =
                        JsonUtil.ParseObject(JsonUtil.ReadTextSmart(files[i]));
                    if (root == null)
                        continue;
                    // Только обычные DPet-профили (manifest.json и animation.json
                    // моделей Shimeji пропускаем).
                    if (JsonUtil.Get(root, "animePos") == null)
                        continue;
                    string name = JsonUtil.GetString(root, "name");
                    if (string.IsNullOrEmpty(name))
                        name = Path.GetFileNameWithoutExtension(files[i]);
                    AddEntry(list, files[i], name);
                }
                catch
                {
                    // Битый профиль просто не попадает в меню.
                }
            }

            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(dir);
            }
            catch
            {
                dirs = new string[0];
            }
            for (int i = 0; i < dirs.Length; i++)
            {
                string modelName, descriptor, kind;
                if (ShimejiLoader.TryDetectFolder(dirs[i], out modelName,
                        out descriptor, out kind))
                    AddEntry(list, descriptor, modelName);
            }

            List<string> archives = new List<string>();
            try
            {
                archives.AddRange(Directory.GetFiles(dir, "*.zip"));
                archives.AddRange(Directory.GetFiles(dir, "*.shimeji"));
            }
            catch
            {
            }
            for (int i = 0; i < archives.Count; i++)
            {
                string zipName, kind;
                if (ShimejiLoader.TryDetectZip(archives[i], out zipName, out kind))
                    AddEntry(list, archives[i], zipName);
            }

            list.Sort(delegate (ProfileEntry a, ProfileEntry b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        private static void AddEntry(List<ProfileEntry> list, string path, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].JsonPath, path,
                        StringComparison.OrdinalIgnoreCase))
                    return;
            }
            ProfileEntry entry = new ProfileEntry();
            entry.JsonPath = path;
            entry.Name = name;
            list.Add(entry);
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
            else if (string.Equals(name, "jump", StringComparison.OrdinalIgnoreCase))
                chain = new string[] { "jump", "fall", "stand" };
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
