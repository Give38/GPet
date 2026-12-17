using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.Xml;

namespace TaskbarCompanion
{
    sealed class RawFrame
    {
        public string ImageKey;
        public double DurationMs;
    }

    sealed class RawClip
    {
        public string Name;
        public List<RawFrame> Frames = new List<RawFrame>();
    }

    // Чтение файлов модели из папки или из архива .zip / .shimeji.
    sealed class ModelSource : IDisposable
    {
        public string RootPath;
        public bool IsZip;
        private ZipArchive zip;
        private FileStream zipStream;
        private List<string> names = new List<string>();
        private Dictionary<string, string> byName =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public List<string> Names
        {
            get { return names; }
        }

        public static ModelSource OpenFolder(string dir)
        {
            ModelSource source = new ModelSource();
            source.RootPath = Path.GetFullPath(dir);
            source.IsZip = false;
            string root = source.RootPath.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string[] files = Directory.GetFiles(source.RootPath, "*",
                SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                string rel = files[i].Substring(root.Length);
                rel = rel.TrimStart('\\', '/').Replace('\\', '/');
                source.AddName(rel);
            }
            return source;
        }

        public static ModelSource OpenZip(string zipPath)
        {
            ModelSource source = new ModelSource();
            source.RootPath = Path.GetFullPath(zipPath);
            source.IsZip = true;
            source.zipStream = new FileStream(source.RootPath, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite);
            source.zip = new ZipArchive(source.zipStream, ZipArchiveMode.Read);
            foreach (ZipArchiveEntry entry in source.zip.Entries)
            {
                string rel = entry.FullName.Replace('\\', '/');
                if (string.IsNullOrEmpty(entry.Name) || rel.EndsWith("/"))
                    continue;
                source.AddName(rel);
            }
            return source;
        }

        private void AddName(string rel)
        {
            if (rel.Length == 0 || byName.ContainsKey(rel))
                return;
            names.Add(rel);
            byName[rel] = rel;
        }

        public bool Has(string rel)
        {
            return rel != null && byName.ContainsKey(NormalizeRel(rel));
        }

        public string Find(string rel)
        {
            if (rel == null)
                return null;
            string found;
            if (byName.TryGetValue(NormalizeRel(rel), out found))
                return found;
            return null;
        }

        public Stream Open(string rel)
        {
            string actual = Find(rel);
            if (actual == null)
                throw new FileNotFoundException(
                    "В модели не найден файл: " + rel);
            if (IsZip)
            {
                ZipArchiveEntry entry = zip.GetEntry(actual.Replace('/', '\\'));
                if (entry == null)
                {
                    foreach (ZipArchiveEntry candidate in zip.Entries)
                    {
                        if (string.Equals(candidate.FullName.Replace('\\', '/'),
                                actual, StringComparison.OrdinalIgnoreCase))
                        {
                            entry = candidate;
                            break;
                        }
                    }
                }
                if (entry == null)
                    throw new FileNotFoundException(
                        "В модели не найден файл: " + rel);
                return entry.Open();
            }
            return File.OpenRead(Path.Combine(RootPath,
                actual.Replace('/', Path.DirectorySeparatorChar)));
        }

        public string ReadText(string rel)
        {
            using (Stream stream = Open(rel))
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        public static string NormalizeRel(string rel)
        {
            if (rel == null)
                return "";
            return rel.Replace('\\', '/').TrimStart('/');
        }

        public void Dispose()
        {
            if (zip != null)
            {
                try { zip.Dispose(); } catch { }
                zip = null;
            }
            if (zipStream != null)
            {
                try { zipStream.Dispose(); } catch { }
                zipStream = null;
            }
        }
    }

    static class ShimejiLoader
    {
        // Один тик оригинального Shimeji (actions.xml и формат .shimeji):
        // таймер Shimeji-ee срабатывает каждые 40 мс, Duration="6" — это 240 мс.
        private const double MsPerTick = 40.0;
        private const int TargetFrameSize = 128;

        public static string ClassicModelDir(string actionsPath)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(actionsPath));
            if (string.Equals(Path.GetFileName(dir), "conf",
                    StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent))
                    return parent;
            }
            return dir;
        }

        public static bool TryDetectFolder(string dir, out string name,
            out string descriptor, out string kind)
        {
            name = "";
            descriptor = "";
            kind = "";
            if (!Directory.Exists(dir))
                return false;

            string manifestPath = Path.Combine(dir, "manifest.json");
            if (File.Exists(manifestPath) && IsBundleManifest(manifestPath))
            {
                kind = "bundle";
                descriptor = manifestPath;
                name = ReadManifestName(manifestPath);
                if (string.IsNullOrEmpty(name))
                    name = CleanModelName(Path.GetFileName(dir));
                return true;
            }

            string actions = Path.Combine(dir, "conf", "actions.xml");
            if (File.Exists(actions))
            {
                kind = "classic";
                descriptor = actions;
                name = CleanModelName(Path.GetFileName(dir));
                return true;
            }

            actions = Path.Combine(dir, "actions.xml");
            if (File.Exists(actions) && Directory.Exists(Path.Combine(dir, "img")))
            {
                kind = "classic";
                descriptor = actions;
                name = CleanModelName(Path.GetFileName(dir));
                return true;
            }
            return false;
        }

        public static bool TryDetectZip(string zipPath, out string name,
            out string kind)
        {
            name = "";
            kind = "";
            try
            {
                using (ModelSource source = ModelSource.OpenZip(zipPath))
                {
                    string manifest = FindBundleManifest(source);
                    if (manifest != null)
                    {
                        kind = "bundle";
                        name = ReadManifestName(source, manifest);
                        if (string.IsNullOrEmpty(name))
                            name = CleanModelName(
                                Path.GetFileNameWithoutExtension(zipPath));
                        return true;
                    }
                    string actions = FindClassicActions(source, true);
                    if (actions != null)
                    {
                        kind = "classic";
                        name = CleanModelName(
                            Path.GetFileNameWithoutExtension(zipPath));
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        public static bool IsBundleManifest(string jsonPath)
        {
            try
            {
                if (!File.Exists(jsonPath))
                    return false;
                Dictionary<string, object> root =
                    JsonUtil.ParseObject(JsonUtil.ReadTextSmart(jsonPath));
                if (root == null)
                    return false;
                if (JsonUtil.Get(root, "animationSchema") == null &&
                    JsonUtil.Get(root, "sprites") == null)
                    return false;
                string dir = Path.GetDirectoryName(jsonPath);
                Dictionary<string, object> schema =
                    JsonUtil.AsDict(JsonUtil.Get(root, "animationSchema"));
                string anim = schema != null
                    ? JsonUtil.GetString(schema, "path") : "";
                if (string.IsNullOrEmpty(anim))
                    anim = "animation.json";
                anim = anim.Replace('/', Path.DirectorySeparatorChar)
                           .Replace('\\', Path.DirectorySeparatorChar);
                return File.Exists(Path.Combine(dir, anim));
            }
            catch
            {
                return false;
            }
        }

        public static PetProfile LoadBundleFolder(string modelDir,
            string manifestPath, string rootDir, string fileName)
        {
            using (ModelSource source = ModelSource.OpenFolder(modelDir))
            {
                string rel = RelativePath(modelDir, manifestPath);
                return LoadBundle(source, rel, rootDir, fileName);
            }
        }

        public static PetProfile LoadClassicFolder(string modelDir,
            string actionsPath, string rootDir, string fileName)
        {
            using (ModelSource source = ModelSource.OpenFolder(modelDir))
            {
                string rel = RelativePath(modelDir, actionsPath);
                return LoadClassic(source, rel, rootDir, fileName);
            }
        }

        public static PetProfile LoadZip(string zipPath, string rootDir,
            string fileName)
        {
            using (ModelSource source = ModelSource.OpenZip(zipPath))
            {
                string manifest = FindBundleManifest(source);
                if (manifest != null)
                    return LoadBundle(source, manifest, rootDir, fileName);
                string actions = FindClassicActions(source, true);
                if (actions != null)
                    return LoadClassic(source, actions, rootDir, fileName);
            }
            throw new InvalidDataException(
                "В архиве не найдена модель Shimeji (manifest.json + animation.json " +
                "или conf/actions.xml):\r\n" + zipPath);
        }

        private static string RelativePath(string dir, string file)
        {
            string root = Path.GetFullPath(dir).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(file);
            if (full.StartsWith(root + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                return full.Substring(root.Length + 1).Replace('\\', '/');
            return Path.GetFileName(full);
        }

        private static string CleanModelName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return name;
            string trimmed = name.Trim();
            if (trimmed.EndsWith(" shimeji", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed.Substring(0, trimmed.Length - 8).Trim();
            return trimmed.Length > 0 ? trimmed : name;
        }

        private static string ReadManifestName(string manifestPath)
        {
            try
            {
                Dictionary<string, object> root =
                    JsonUtil.ParseObject(JsonUtil.ReadTextSmart(manifestPath));
                return JsonUtil.GetString(root, "name");
            }
            catch
            {
                return "";
            }
        }

        private static string ReadManifestName(ModelSource source, string rel)
        {
            try
            {
                Dictionary<string, object> root =
                    JsonUtil.ParseObject(source.ReadText(rel));
                return JsonUtil.GetString(root, "name");
            }
            catch
            {
                return "";
            }
        }

        private static string FindBundleManifest(ModelSource source)
        {
            List<string> candidates = new List<string>();
            foreach (string name in source.Names)
            {
                if (name.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "manifest.json",
                        StringComparison.OrdinalIgnoreCase))
                    candidates.Add(name);
            }
            candidates.Sort(delegate(string a, string b)
            {
                return a.Length.CompareTo(b.Length);
            });
            for (int i = 0; i < candidates.Count; i++)
            {
                string manifestRel = candidates[i];
                string prefix = "";
                int slash = manifestRel.LastIndexOf('/');
                if (slash >= 0)
                    prefix = manifestRel.Substring(0, slash + 1);
                try
                {
                    Dictionary<string, object> root =
                        JsonUtil.ParseObject(source.ReadText(manifestRel));
                    if (root == null)
                        continue;
                    string anim = "animation.json";
                    Dictionary<string, object> schema =
                        JsonUtil.AsDict(JsonUtil.Get(root, "animationSchema"));
                    if (schema != null)
                    {
                        string path = JsonUtil.GetString(schema, "path");
                        if (!string.IsNullOrEmpty(path))
                            anim = path;
                    }
                    if (source.Has(prefix + ModelSource.NormalizeRel(anim)))
                        return manifestRel;
                }
                catch
                {
                }
            }
            return null;
        }

        private static string FindClassicActions(ModelSource source, bool needConf)
        {
            string best = null;
            foreach (string name in source.Names)
            {
                string lower = name.ToLowerInvariant();
                bool ok = needConf
                    ? (lower == "conf/actions.xml" || lower.EndsWith("/conf/actions.xml"))
                    : (lower == "actions.xml" || lower.EndsWith("/actions.xml"));
                if (!ok)
                    continue;
                // Для формата после распаковки предпочитаем conf/actions.xml.
                if (!needConf && lower.EndsWith("/conf/actions.xml"))
                    return name;
                if (best == null || name.Length < best.Length)
                    best = name;
            }
            return best;
        }

        // ------------------------------------------------------------------
        // Формат .shimeji / Shimeji web: manifest.json + animation.json + sprites
        // ------------------------------------------------------------------
        private static PetProfile LoadBundle(ModelSource source, string manifestRel,
            string rootDir, string fileName)
        {
            Dictionary<string, object> manifest =
                JsonUtil.ParseObject(source.ReadText(manifestRel));
            if (manifest == null)
                throw new InvalidDataException(
                    "Некорректный manifest.json модели:\r\n" + manifestRel);

            string name = JsonUtil.GetString(manifest, "name");
            if (string.IsNullOrEmpty(name))
                name = CleanModelName(Path.GetFileNameWithoutExtension(
                    fileName ?? "Shimeji"));

            string prefix = "";
            int slash = manifestRel.LastIndexOf('/');
            if (slash >= 0)
                prefix = manifestRel.Substring(0, slash + 1);

            Dictionary<string, object> sprites =
                JsonUtil.AsDict(JsonUtil.Get(manifest, "sprites"));
            string basePath = sprites != null
                ? JsonUtil.GetString(sprites, "basePath") : "";
            if (string.IsNullOrEmpty(basePath))
                basePath = "sprites/";
            if (!basePath.EndsWith("/") && !basePath.EndsWith("\\"))
                basePath += "/";
            string pattern = sprites != null
                ? JsonUtil.GetString(sprites, "filePattern") : "";
            if (string.IsNullOrEmpty(pattern))
                pattern = "%04d.webp";
            string spriteBase = prefix +
                ModelSource.NormalizeRel(basePath);

            string animRel = prefix + "animation.json";
            Dictionary<string, object> schema =
                JsonUtil.AsDict(JsonUtil.Get(manifest, "animationSchema"));
            if (schema != null)
            {
                string p = JsonUtil.GetString(schema, "path");
                if (!string.IsNullOrEmpty(p))
                    animRel = prefix + ModelSource.NormalizeRel(p);
            }

            Dictionary<string, object> animRoot =
                JsonUtil.ParseObject(source.ReadText(animRel));
            if (animRoot == null)
                throw new InvalidDataException(
                    "Некорректный animation.json модели:\r\n" + animRel);

            object[] animations = AsArray(JsonUtil.Get(animRoot, "animations"));
            Dictionary<string, Dictionary<string, object>> byKey =
                new Dictionary<string, Dictionary<string, object>>(
                    StringComparer.OrdinalIgnoreCase);
            if (animations != null)
            {
                for (int i = 0; i < animations.Length; i++)
                {
                    Dictionary<string, object> anim =
                        animations[i] as Dictionary<string, object>;
                    if (anim == null)
                        continue;
                    string key = JsonUtil.GetString(anim, "key");
                    if (!string.IsNullOrEmpty(key) && !byKey.ContainsKey(key))
                        byKey[key] = anim;
                }
            }

            Dictionary<string, object> aStand = FindAnim(byKey,
                "stand_left", "stand_right");
            if (aStand == null) aStand = FindAnimByType(byKey, "GROUND", "STAND");
            Dictionary<string, object> aWalk = FindAnim(byKey,
                "walk_left", "walk_right");
            if (aWalk == null) aWalk = FindAnimByType(byKey, "GROUND", "WALK");
            Dictionary<string, object> aSit = FindAnim(byKey,
                "sit_left", "sit_right", "sit_dangle_left", "sit_dangle_right",
                "sit_down_left", "sit_down_right", "sit_look_up_left",
                "sit_look_up_right");
            if (aSit == null) aSit = FindAnimBySubtype(byKey, "SIT");
            Dictionary<string, object> aGreet = FindAnim(byKey,
                "wink_left", "wink_right", "sprawl_left", "sprawl_right",
                "tripping_left", "tripping_right", "sit_look_up_left");
            if (aGreet == null) aGreet = FindAnimBySubtype(byKey, "WINK");
            Dictionary<string, object> aClimb = FindAnim(byKey,
                "climb_left", "climb_right");
            if (aClimb == null) aClimb = FindAnimByType(byKey, "WALL", "CLIMB");
            Dictionary<string, object> aCrawl = FindAnim(byKey,
                "climb_ceiling_left", "climb_ceiling_right",
                "crawl_left", "crawl_right");
            if (aCrawl == null) aCrawl = FindAnimByType(byKey, "CEILING", "HANG");
            Dictionary<string, object> aFall = FindAnim(byKey, "fall");
            if (aFall == null) aFall = FindAnimByType(byKey, "AIR", "FALL");
            Dictionary<string, object> aBounce = FindAnim(byKey,
                "bounce_left", "bounce_right");
            if (aBounce == null) aBounce = FindAnimBySubtype(byKey, "BOUNCE");
            Dictionary<string, object> aDrag = FindAnim(byKey, "drag");
            if (aDrag == null) aDrag = FindAnimByType(byKey, "USER", "DRAG");
            Dictionary<string, object> aJump = FindAnim(byKey,
                "jump_up_left", "jump_up_right", "jump_left", "jump_right");
            if (aJump == null) aJump = FindAnimByType(byKey, "AIR", "JUMP");

            List<RawClip> clips = new List<RawClip>();
            AddBundleClip(clips, "stand", aStand, spriteBase, pattern);
            AddBundleClip(clips, "walk", aWalk, spriteBase, pattern);
            AddBundleClip(clips, "sit", aSit, spriteBase, pattern);
            AddBundleClip(clips, "greet", aGreet, spriteBase, pattern);
            AddBundleClip(clips, "climb", aClimb, spriteBase, pattern);
            AddBundleClip(clips, "crawl", aCrawl, spriteBase, pattern);
            AddFallClip(clips, aFall, aBounce, spriteBase, pattern);
            AddBundleClip(clips, "drag", aDrag, spriteBase, pattern);
            AddBundleClip(clips, "jump", aJump, spriteBase, pattern);

            if (clips.Count == 0)
                throw new InvalidDataException(
                    "В animation.json нет ни одной подходящей анимации:\r\n" +
                    animRel);

            PetProfile profile = new PetProfile();
            profile.RootDir = rootDir;
            profile.Dir = source.RootPath;
            profile.FileName = fileName;
            profile.JsonPath = source.IsZip
                ? source.RootPath
                : Path.Combine(source.RootPath,
                    manifestRel.Replace('/', Path.DirectorySeparatorChar));
            profile.SpritePath = profile.JsonPath;
            profile.Name = name;

            BuildClips(profile, clips, source);
            if (profile.Get("stand") == null)
                throw new InvalidDataException(
                    "В модели Shimeji не нашлась анимация stand:\r\n" +
                    profile.JsonPath);
            return profile;
        }

        private static void AddBundleClip(List<RawClip> clips, string name,
            Dictionary<string, object> anim, string spriteBase, string pattern)
        {
            RawClip clip = BundleClip(name, anim, spriteBase, pattern);
            if (clip != null && clip.Frames.Count > 0)
                clips.Add(clip);
        }

        private static RawClip BundleClip(string name,
            Dictionary<string, object> anim, string spriteBase, string pattern)
        {
            if (anim == null)
                return null;
            object[] frames = AsArray(JsonUtil.Get(anim, "frames"));
            if (frames == null)
                return null;
            RawClip clip = new RawClip();
            clip.Name = name;
            for (int i = 0; i < frames.Length && i < 120; i++)
            {
                Dictionary<string, object> f =
                    frames[i] as Dictionary<string, object>;
                if (f == null)
                    continue;
                int sprite = JsonUtil.GetInt(f, "sprite", -1);
                if (sprite < 0)
                    continue;
                double ticks = JsonUtil.GetDouble(f, "durationTicks", 6);
                RawFrame frame = new RawFrame();
                frame.ImageKey = spriteBase + FormatSpriteName(pattern, sprite);
                frame.DurationMs = ticks > 0.1 ? ticks * MsPerTick : 240.0;
                clip.Frames.Add(frame);
            }
            return clip;
        }

        private static void AddFallClip(List<RawClip> clips,
            Dictionary<string, object> fallAnim,
            Dictionary<string, object> bounceAnim, string spriteBase,
            string pattern)
        {
            if (fallAnim == null)
                return;
            RawClip fall = BundleClip("fall", fallAnim, spriteBase, pattern);
            RawClip bounce = BundleClip("fall", bounceAnim, spriteBase, pattern);
            if (fall == null || fall.Frames.Count == 0)
                return;
            RawClip clip = new RawClip();
            clip.Name = "fall";
            clip.Frames.Add(fall.Frames[0]);
            if (bounce != null)
            {
                for (int i = 0; i < bounce.Frames.Count && i < 30; i++)
                    clip.Frames.Add(bounce.Frames[i]);
            }
            clips.Add(clip);
        }

        private static string FormatSpriteName(string pattern, int index)
        {
            return Regex.Replace(pattern, "%0?(\\d*)d", delegate(Match match)
            {
                int width = 0;
                int.TryParse(match.Groups[1].Value,
                    NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out width);
                if (width > 0)
                    return index.ToString("D" + width.ToString(
                        CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture);
                return index.ToString(CultureInfo.InvariantCulture);
            });
        }

        private static Dictionary<string, object> FindAnim(
            Dictionary<string, Dictionary<string, object>> map,
            params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                Dictionary<string, object> anim;
                if (map.TryGetValue(keys[i], out anim))
                    return anim;
            }
            return null;
        }

        private static Dictionary<string, object> FindAnimByType(
            Dictionary<string, Dictionary<string, object>> map,
            string type, string subtype)
        {
            foreach (KeyValuePair<string, Dictionary<string, object>> pair in map)
            {
                Dictionary<string, object> anim = pair.Value;
                if (!string.Equals(JsonUtil.GetString(anim, "type"), type,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(JsonUtil.GetString(anim, "subtype"), subtype,
                        StringComparison.OrdinalIgnoreCase))
                    return anim;
            }
            return null;
        }

        private static Dictionary<string, object> FindAnimBySubtype(
            Dictionary<string, Dictionary<string, object>> map, string part)
        {
            foreach (KeyValuePair<string, Dictionary<string, object>> pair in map)
            {
                Dictionary<string, object> anim = pair.Value;
                string subtype = JsonUtil.GetString(anim, "subtype");
                if (subtype.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                    return anim;
            }
            return null;
        }

        private static object[] AsArray(object value)
        {
            if (value == null)
                return null;
            object[] array = value as object[];
            if (array != null)
                return array;
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable == null || value is string ||
                value is Dictionary<string, object>)
                return null;
            List<object> list = new List<object>();
            foreach (object item in enumerable)
                list.Add(item);
            return list.ToArray();
        }

        // ------------------------------------------------------------------
        // Классический Shimeji-ee (PC): conf/actions.xml + img/*.png
        // ------------------------------------------------------------------
        private static PetProfile LoadClassic(ModelSource source, string actionsRel,
            string rootDir, string fileName)
        {
            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;
            XmlReaderSettings settings = new XmlReaderSettings();
            settings.DtdProcessing = DtdProcessing.Prohibit;
            settings.XmlResolver = null;
            using (Stream stream = source.Open(actionsRel))
            using (XmlReader reader = XmlReader.Create(stream, settings))
                doc.Load(reader);

            Dictionary<string, XmlElement> actions =
                new Dictionary<string, XmlElement>(StringComparer.OrdinalIgnoreCase);
            foreach (XmlNode node in doc.GetElementsByTagName("*"))
            {
                XmlElement el = node as XmlElement;
                if (el == null || el.LocalName != "Action")
                    continue;
                string actionName = el.GetAttribute("Name");
                if (!string.IsNullOrEmpty(actionName) &&
                    !actions.ContainsKey(actionName))
                    actions[actionName] = el;
            }
            if (actions.Count == 0)
                throw new InvalidDataException(
                    "В actions.xml нет ни одного действия:\r\n" + actionsRel);

            Dictionary<string, string> imageMap = BuildImageMap(source);

            List<RawClip> clips = new List<RawClip>();
            AddClassicClip(clips, source, "stand", imageMap, actions,
                "Stand", "Sit");
            AddClassicClip(clips, source, "walk", imageMap, actions,
                "Walk", "Run", "Dash");
            AddClassicClip(clips, source, "sit", imageMap, actions,
                "Sit", "SitAndDangleLegs", "SitAndLookUp", "SitWithLegsDown",
                "Sprawl");
            AddClassicClip(clips, source, "greet", imageMap, actions,
                "SitAndSpinHeadAction", "Wink", "SitAndSpinHead",
                "SitAndLookUp", "Sprawl", "Sit");
            AddClassicClip(clips, source, "climb", imageMap, actions,
                "ClimbWall", "Climb");
            AddClassicClip(clips, source, "crawl", imageMap, actions,
                "ClimbCeiling", "Crawl");
            AddClassicFallClip(clips, source, imageMap, actions,
                "Falling", "FallWithIe", "Thrown",
                "Bouncing", "Bounce", "Land");
            AddClassicDragClip(clips, source, imageMap, actions);
            AddClassicClip(clips, source, "jump", imageMap, actions,
                "Jumping", "Jump", "JumpUp");

            if (clips.Count == 0)
                throw new InvalidDataException(
                    "В actions.xml не нашлось подходящих анимаций:\r\n" + actionsRel);

            PetProfile profile = new PetProfile();
            profile.RootDir = rootDir;
            profile.Dir = source.RootPath;
            profile.FileName = fileName;
            profile.JsonPath = source.IsZip
                ? source.RootPath
                : Path.Combine(source.RootPath,
                    actionsRel.Replace('/', Path.DirectorySeparatorChar));
            profile.SpritePath = profile.JsonPath;
            string displayName = CleanModelName(
                Path.GetFileNameWithoutExtension(fileName ?? ""));
            if (string.IsNullOrEmpty(displayName))
                displayName = CleanModelName(Path.GetFileNameWithoutExtension(
                    source.RootPath.TrimEnd('\\', '/')));
            profile.Name = displayName;

            BuildClips(profile, clips, source);
            if (profile.Get("stand") == null)
                throw new InvalidDataException(
                    "В модели Shimeji не нашлась анимация stand:\r\n" +
                    profile.JsonPath);
            return profile;
        }

        private static Dictionary<string, string> BuildImageMap(ModelSource source)
        {
            Dictionary<string, string> map =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in source.Names)
            {
                string lower = name.ToLowerInvariant();
                if (!(lower.EndsWith(".png") || lower.EndsWith(".jpg") ||
                      lower.EndsWith(".jpeg") || lower.EndsWith(".gif")))
                    continue;
                if (lower.Contains("/unused/") || lower.StartsWith("unused/"))
                    continue;
                string baseName = Path.GetFileName(name);
                if (string.Equals(baseName, "icon.png",
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                bool inImg = lower.StartsWith("img/") || lower.Contains("/img/");
                string existing;
                if (map.TryGetValue(baseName, out existing))
                {
                    bool existingInImg = existing.ToLowerInvariant().StartsWith("img/") ||
                        existing.ToLowerInvariant().Contains("/img/");
                    if (existingInImg || !inImg)
                        continue;
                }
                map[baseName] = name;
            }
            return map;
        }

        private static string ResolveClassicImage(ModelSource source,
            Dictionary<string, string> imageMap, string image)
        {
            if (string.IsNullOrEmpty(image))
                return null;
            string path = image.Replace('\\', '/');
            int slash = path.LastIndexOf('/');
            string baseName = slash >= 0 ? path.Substring(slash + 1) : path;
            string found;
            if (imageMap.TryGetValue(baseName, out found))
                return found;
            string direct = ModelSource.NormalizeRel(path);
            string actual = source.Find(direct);
            if (actual != null)
                return actual;
            return null;
        }

        private static List<XmlElement> FirstAnimationPoses(XmlElement action)
        {
            if (action == null)
                return null;
            foreach (XmlNode child in action.ChildNodes)
            {
                XmlElement anim = child as XmlElement;
                if (anim == null || anim.LocalName != "Animation")
                    continue;
                List<XmlElement> poses = new List<XmlElement>();
                foreach (XmlNode pn in anim.ChildNodes)
                {
                    XmlElement pose = pn as XmlElement;
                    if (pose != null && pose.LocalName == "Pose")
                        poses.Add(pose);
                }
                if (poses.Count > 0)
                    return poses;
            }
            return null;
        }

        private static RawClip ClassicClip(ModelSource source,
            Dictionary<string, string> imageMap, string clipName,
            List<XmlElement> poses)
        {
            if (poses == null || poses.Count == 0)
                return null;
            RawClip clip = new RawClip();
            clip.Name = clipName;
            for (int i = 0; i < poses.Count && i < 120; i++)
            {
                XmlElement pose = poses[i];
                string rel = ResolveClassicImage(source, imageMap,
                    pose.GetAttribute("Image"));
                if (rel == null)
                    continue;
                double ticks = 6.0;
                string duration = pose.GetAttribute("Duration");
                if (!string.IsNullOrEmpty(duration))
                    double.TryParse(duration, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out ticks);
                if (ticks <= 0.1)
                    ticks = 6.0;
                RawFrame frame = new RawFrame();
                frame.ImageKey = rel;
                frame.DurationMs = ticks * MsPerTick;
                clip.Frames.Add(frame);
            }
            return clip.Frames.Count > 0 ? clip : null;
        }

        private static void AddClassicClip(List<RawClip> clips,
            ModelSource source, string clipName,
            Dictionary<string, string> imageMap,
            Dictionary<string, XmlElement> actions, params string[] actionNames)
        {
            for (int i = 0; i < actionNames.Length; i++)
            {
                XmlElement action;
                if (!actions.TryGetValue(actionNames[i], out action))
                    continue;
                RawClip clip = ClassicClip(source, imageMap, clipName,
                    FirstAnimationPoses(action));
                if (clip != null)
                {
                    clips.Add(clip);
                    return;
                }
            }
        }

        private static void AddClassicFallClip(List<RawClip> clips,
            ModelSource source,
            Dictionary<string, string> imageMap,
            Dictionary<string, XmlElement> actions,
            params string[] names)
        {
            // Первые имена — кадр падения, последние три — приземление.
            int fallCount = names.Length - 3;
            RawClip fall = null;
            for (int i = 0; i < fallCount && fall == null; i++)
            {
                XmlElement action;
                if (!actions.TryGetValue(names[i], out action))
                    continue;
                fall = ClassicClip(source, imageMap, "fall",
                    FirstAnimationPoses(action));
            }
            if (fall == null)
                return;
            RawClip result = new RawClip();
            result.Name = "fall";
            result.Frames.Add(fall.Frames[0]);
            for (int i = fallCount; i < names.Length; i++)
            {
                XmlElement action;
                if (!actions.TryGetValue(names[i], out action))
                    continue;
                RawClip bounce = ClassicClip(source, imageMap, "fall",
                    FirstAnimationPoses(action));
                if (bounce == null)
                    continue;
                for (int k = 0; k < bounce.Frames.Count && k < 30; k++)
                    result.Frames.Add(bounce.Frames[k]);
                break;
            }
            clips.Add(result);
        }

        private static void AddClassicDragClip(List<RawClip> clips,
            ModelSource source,
            Dictionary<string, string> imageMap,
            Dictionary<string, XmlElement> actions)
        {
            XmlElement dragged;
            if (actions.TryGetValue("Dragged", out dragged))
            {
                foreach (XmlNode node in dragged.ChildNodes)
                {
                    XmlElement reference = node as XmlElement;
                    if (reference == null ||
                        reference.LocalName != "ActionReference")
                        continue;
                    XmlElement target;
                    if (!actions.TryGetValue(reference.GetAttribute("Name"),
                            out target))
                        continue;
                    RawClip clip = ClassicClip(source, imageMap, "drag",
                        FirstAnimationPoses(target));
                    if (clip != null)
                    {
                        clips.Add(clip);
                        return;
                    }
                }
            }
            string[] fallback = new string[] { "Pinched", "Resisting", "Drag" };
            for (int i = 0; i < fallback.Length; i++)
            {
                XmlElement action;
                if (!actions.TryGetValue(fallback[i], out action))
                    continue;
                RawClip clip = ClassicClip(source, imageMap, "drag",
                    FirstAnimationPoses(action));
                if (clip != null)
                {
                    clips.Add(clip);
                    return;
                }
            }
        }

        // ------------------------------------------------------------------
        // Сборка общего листа кадров и клипов
        // ------------------------------------------------------------------
        private static void BuildClips(PetProfile profile, List<RawClip> clips,
            ModelSource source)
        {
            Dictionary<string, Bitmap> images =
                new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (int i = 0; i < clips.Count; i++)
                {
                    RawClip clip = clips[i];
                    for (int k = 0; k < clip.Frames.Count; k++)
                    {
                        string key = clip.Frames[k].ImageKey;
                        if (images.ContainsKey(key))
                            continue;
                        Bitmap bmp;
                        using (Stream stream = source.Open(key))
                            bmp = DecodeImage(stream, key);
                        images[key] = bmp;
                    }
                }
                if (images.Count == 0)
                    throw new InvalidDataException(
                        "Не удалось загрузить ни одного кадра модели:\r\n" +
                        profile.SpritePath);

                // Видимые границы каждого кадра, затем каждой анимации.
                Dictionary<string, Rectangle> imageBounds =
                    new Dictionary<string, Rectangle>(StringComparer.OrdinalIgnoreCase);
                Rectangle bounds = Rectangle.Empty;
                foreach (KeyValuePair<string, Bitmap> pair in images)
                {
                    Rectangle b = FindOpaqueBounds(pair.Value);
                    imageBounds[pair.Key] = b;
                    bounds = UnionRect(bounds, b);
                }
                if (bounds.Width <= 0 || bounds.Height <= 0)
                    throw new InvalidDataException(
                        "Спрайты модели полностью прозрачные:\r\n" +
                        profile.SpritePath);

                Dictionary<RawClip, Rectangle> clipBounds =
                    new Dictionary<RawClip, Rectangle>();
                Rectangle floorBounds = Rectangle.Empty;
                for (int i = 0; i < clips.Count; i++)
                {
                    RawClip clip = clips[i];
                    Rectangle cb = Rectangle.Empty;
                    for (int k = 0; k < clip.Frames.Count; k++)
                    {
                        Rectangle fb;
                        if (imageBounds.TryGetValue(
                                clip.Frames[k].ImageKey, out fb))
                            cb = UnionRect(cb, fb);
                    }
                    clipBounds[clip] = cb;
                    if (!IsSurfaceClip(clip.Name))
                        floorBounds = UnionRect(floorBounds, cb);
                }
                if (floorBounds.Width <= 0 || floorBounds.Height <= 0)
                    floorBounds = bounds;

                int maxDim = Math.Max(bounds.Width, bounds.Height);
                double scale = maxDim > TargetFrameSize
                    ? (double)TargetFrameSize / maxDim : 1.0;
                int frameW = Math.Max(1, (int)Math.Round(bounds.Width * scale));
                int frameH = Math.Max(1, (int)Math.Round(bounds.Height * scale));

                int columns = 1;
                for (int i = 0; i < clips.Count; i++)
                {
                    if (clips[i].Frames.Count > columns)
                        columns = clips[i].Frames.Count;
                }
                int rows = clips.Count;

                Bitmap sheet = new Bitmap(frameW * columns, frameH * rows,
                    PixelFormat.Format32bppArgb);
                ImageAttributes attrs = new ImageAttributes();
                attrs.SetWrapMode(WrapMode.TileFlipXY);
                using (Graphics g = Graphics.FromImage(sheet))
                {
                    g.Clear(Color.Transparent);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = scale < 0.999
                        ? InterpolationMode.HighQualityBicubic
                        : InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                    for (int row = 0; row < rows; row++)
                    {
                        RawClip clip = clips[row];
                        // У Shimeji у каждой позы своя опорная точка. Чтобы
                        // персонаж не «висел» в стороне от стены или потолка,
                        // выравниваем кадры по нужному краю: лазание — по
                        // правому краю (после отражения — по левому), ползание
                        // по потолку — по верху, остальные — по низу.
                        Rectangle src = IsSurfaceClip(clip.Name)
                            ? clipBounds[clip] : floorBounds;
                        int destW = Math.Max(1, (int)Math.Round(src.Width * scale));
                        int destH = Math.Max(1, (int)Math.Round(src.Height * scale));
                        if (destW > frameW) destW = frameW;
                        if (destH > frameH) destH = frameH;
                        int destX;
                        int destY;
                        if (string.Equals(clip.Name, "climb",
                                StringComparison.OrdinalIgnoreCase))
                        {
                            destX = frameW - destW;
                            destY = frameH - destH;
                        }
                        else if (string.Equals(clip.Name, "crawl",
                                StringComparison.OrdinalIgnoreCase))
                        {
                            destX = (frameW - destW) / 2;
                            destY = 0;
                        }
                        else
                        {
                            destX = (frameW - destW) / 2;
                            destY = frameH - destH;
                        }
                        if (destX < 0) destX = 0;
                        if (destY < 0) destY = 0;

                        for (int col = 0; col < clip.Frames.Count; col++)
                        {
                            Bitmap image = images[clip.Frames[col].ImageKey];
                            g.ResetTransform();
                            // Спрайты Shimeji нарисованы лицом влево;
                            // отражаем их, чтобы работало штатное
                            // отражение при движении влево.
                            g.TranslateTransform(col * frameW + destX + destW,
                                row * frameH + destY);
                            g.ScaleTransform(-1, 1);
                            g.DrawImage(image,
                                new Rectangle(0, 0, destW, destH),
                                src.X, src.Y, src.Width, src.Height,
                                GraphicsUnit.Pixel, attrs);
                        }
                    }
                    g.ResetTransform();
                }
                attrs.Dispose();

                profile.Sheet = sheet;
                profile.FrameWidth = frameW;
                profile.FrameHeight = frameH;

                for (int row = 0; row < rows; row++)
                {
                    RawClip clip = clips[row];
                    AnimClip anim = new AnimClip();
                    anim.Name = clip.Name;
                    anim.Line = row + 1;
                    anim.Count = clip.Frames.Count;
                    anim.FrameMs = new double[clip.Frames.Count];
                    double total = 0;
                    for (int i = 0; i < clip.Frames.Count; i++)
                    {
                        double ms = clip.Frames[i].DurationMs;
                        if (ms < 1.0) ms = 100.0;
                        anim.FrameMs[i] = ms;
                        total += ms;
                    }
                    anim.DurationMs = Math.Max(1.0, total);
                    profile.Clips[clip.Name] = anim;
                }
            }
            finally
            {
                foreach (KeyValuePair<string, Bitmap> pair in images)
                {
                    try { pair.Value.Dispose(); } catch { }
                }
            }
        }

        private static bool IsSurfaceClip(string name)
        {
            return string.Equals(name, "climb", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "crawl", StringComparison.OrdinalIgnoreCase);
        }

        private static Rectangle UnionRect(Rectangle a, Rectangle b)
        {
            if (a.Width <= 0 || a.Height <= 0)
                return b;
            if (b.Width <= 0 || b.Height <= 0)
                return a;
            int left = Math.Min(a.Left, b.Left);
            int top = Math.Min(a.Top, b.Top);
            int right = Math.Max(a.Right, b.Right);
            int bottom = Math.Max(a.Bottom, b.Bottom);
            return new Rectangle(left, top, right - left, bottom - top);
        }

        private static Rectangle FindOpaqueBounds(Bitmap bmp)
        {
            int minX = int.MaxValue, minY = int.MaxValue;
            int maxX = -1, maxY = -1;
            Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                byte[] bytes = new byte[stride * bmp.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                for (int y = 0; y < bmp.Height; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        if (bytes[row + x * 4 + 3] <= 8)
                            continue;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            if (maxX < minX || maxY < minY)
                return Rectangle.Empty;
            return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        private static Bitmap DecodeImage(Stream stream, string name)
        {
            using (MemoryStream memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                memory.Position = 0;
                if (name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
                    return DecodeWithWpf(memory);
                try
                {
                    using (Bitmap source = new Bitmap(memory))
                        return CloneArgb(source);
                }
                catch
                {
                    memory.Position = 0;
                    return DecodeWithWpf(memory);
                }
            }
        }

        private static Bitmap CloneArgb(Bitmap source)
        {
            Bitmap result = new Bitmap(source.Width, source.Height,
                PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                // Явный прямоугольник в пикселях: DrawImageUnscaled учитывает DPI
                // картинки и может уменьшить кадр Shimeji с нестандартным DPI.
                g.DrawImage(source,
                    new Rectangle(0, 0, source.Width, source.Height),
                    0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
            }
            return result;
        }

        private static Bitmap DecodeWithWpf(Stream stream)
        {
            BitmapDecoder decoder = BitmapDecoder.Create(stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            BitmapFrame frame = decoder.Frames[0];
            FormatConvertedBitmap converted = new FormatConvertedBitmap(frame,
                System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int w = converted.PixelWidth;
            int h = converted.PixelHeight;
            byte[] pixels = new byte[w * h * 4];
            converted.CopyPixels(pixels, w * 4, 0);
            Bitmap bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, w, h),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return bitmap;
        }
    }
}
