using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TaskbarCompanion
{
    static class Program
    {
        public const string AppName = "Give Pet";
        public const string ShortName = "GPet";

        [STAThread]
        static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\GPet.SingleInstance",
                out createdNew))
            {
                if (!createdNew)
                    return;

                try
                {
                    Native.SetProcessDPIAware();
                }
                catch
                {
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                try
                {
                    AppConfig config = AppConfig.LoadOrCreate();
                    PetProfile profile = PetProfile.Load(config.Profile, config.Pet);

                    config.Profile = profile.Dir;
                    config.Pet = profile.FileName;
                    try
                    {
                        config.Save();
                    }
                    catch
                    {
                    }

                    Application.Run(new CompanionContext(config, profile));
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        "Не удалось запустить Give Pet.\r\n\r\n" + ex.Message,
                        Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }

                GC.KeepAlive(mutex);
            }
        }
    }

    sealed class AppConfig
    {
        public string Profile = "";
        public string Pet = "";
        public double Scale = 1.0;
        public int Speed = 7;
        public int Screen = 0;

        public static string ConfigPath
        {
            get
            {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "gpet.json");
            }
        }

        public static AppConfig LoadOrCreate()
        {
            if (File.Exists(ConfigPath))
            {
                try
                {
                    Dictionary<string, object> root =
                        JsonUtil.ParseObject(JsonUtil.ReadTextSmart(ConfigPath));
                    if (root != null)
                    {
                        AppConfig config = new AppConfig();
                        config.Profile = ResolvePath(JsonUtil.GetString(root, "profile"));
                        config.Pet = JsonUtil.GetString(root, "pet");
                        config.Scale = JsonUtil.GetDouble(root, "scale", 1.0);
                        config.Speed = JsonUtil.GetInt(root, "speed", 7);
                        config.Screen = JsonUtil.GetInt(root, "screen", 0);
                        if (config.Scale <= 0) config.Scale = 1.0;
                        if (config.Speed <= 0) config.Speed = 7;
                        if (!string.IsNullOrEmpty(config.Profile))
                            return config;
                    }
                }
                catch
                {
                }
            }

            AppConfig result = new AppConfig();
            result.Profile = FindDefaultProfileDir();
            return result;
        }

        public void Save()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"profile\": " + JsonUtil.Quote(Profile) + ",");
            sb.AppendLine("  \"pet\": " + JsonUtil.Quote(Pet) + ",");
            sb.AppendLine("  \"scale\": " +
                Scale.ToString("0.###", CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"speed\": " +
                Speed.ToString(CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"screen\": " +
                Screen.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("}");

            File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(false));
        }

        private static string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;
            try
            {
                path = Environment.ExpandEnvironmentVariables(path);
                if (!Path.IsPathRooted(path))
                    path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path);
                return Path.GetFullPath(path);
            }
            catch
            {
                return path;
            }
        }

        private static string FindDefaultProfileDir()
        {
            try
            {
                string local = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "models");
                if (Directory.Exists(local) &&
                    Directory.GetFiles(local, "*.json").Length > 0)
                    return local;
            }
            catch
            {
            }

            string appData = Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData);
            string profiles = Path.Combine(appData, "DesktopPet", "UserData",
                "profiles");
            string downSteam = Path.Combine(profiles, "databaseDownSteam");

            try
            {
                if (Directory.Exists(downSteam) &&
                    Directory.GetFiles(downSteam, "*.json").Length > 0)
                    return downSteam;
                if (Directory.Exists(profiles))
                {
                    string[] dirs = Directory.GetDirectories(profiles);
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        if (Directory.GetFiles(dirs[i], "*.json").Length > 0)
                            return dirs[i];
                    }
                }
            }
            catch
            {
            }

            return downSteam;
        }
    }

    sealed class CompanionContext : ApplicationContext
    {
        private readonly AppConfig config;
        private PetProfile profile;
        private LayeredPetWindow pet;
        private NotifyIcon tray;
        private ContextMenuStrip menu;
        private IntPtr iconHandle = IntPtr.Zero;
        private bool cleaned;

        public CompanionContext(AppConfig config, PetProfile profile)
        {
            this.config = config;
            this.profile = profile;

            pet = new LayeredPetWindow(profile, config);
            pet.RightClicked += ShowMenu;

            menu = new ContextMenuStrip();
            menu.Opening += delegate
            {
                RebuildMenu();
                if (pet != null)
                    pet.Pause(true);
            };
            menu.Closed += delegate { if (pet != null) pet.Pause(false); };
            RebuildMenu();

            tray = new NotifyIcon();
            tray.ContextMenuStrip = menu;
            tray.Text = TrayText(profile.Name);
            tray.DoubleClick += delegate { if (pet != null) pet.Greet(); };
            UpdateTrayIcon();
            tray.Visible = true;
        }

        private void ShowMenu()
        {
            try
            {
                menu.Show(Cursor.Position);
            }
            catch
            {
            }
        }

        private void RebuildMenu()
        {
            if (menu == null)
                return;

            menu.Items.Clear();

            ToolStripMenuItem header = new ToolStripMenuItem(profile.Name);
            header.Enabled = false;
            menu.Items.Add(header);

            ToolStripMenuItem models = new ToolStripMenuItem("Сменить модель");
            List<ProfileEntry> entries = PetProfile.Discover(profile.Dir);
            for (int i = 0; i < entries.Count; i++)
            {
                ProfileEntry entry = entries[i];
                ToolStripMenuItem item = new ToolStripMenuItem(entry.Name);
                item.Checked = string.Equals(entry.JsonPath, profile.JsonPath,
                    StringComparison.OrdinalIgnoreCase);
                string path = entry.JsonPath;
                item.Click += delegate { SwitchProfile(path); };
                models.DropDownItems.Add(item);
            }
            if (entries.Count == 0)
                models.Enabled = false;
            menu.Items.Add(models);

            ToolStripMenuItem sizes = new ToolStripMenuItem("Размер");
            double[] scales = new double[] { 0.75, 1.0, 1.25, 1.5, 2.0 };
            for (int i = 0; i < scales.Length; i++)
            {
                double value = scales[i];
                ToolStripMenuItem item = new ToolStripMenuItem(
                    (int)Math.Round(value * 100.0) + "%");
                item.Checked = Math.Abs(config.Scale - value) < 0.01;
                item.Click += delegate { ApplyScale(value); };
                sizes.DropDownItems.Add(item);
            }
            menu.Items.Add(sizes);

            ToolStripMenuItem screens = new ToolStripMenuItem("Экран");
            Screen[] all = Screen.AllScreens;
            for (int i = 0; i < all.Length; i++)
            {
                int index = i;
                Rectangle bounds = all[i].Bounds;
                ToolStripMenuItem item = new ToolStripMenuItem(
                    "Экран " + (i + 1) + " (" + bounds.Width + "x" +
                    bounds.Height + ")");
                item.Checked = i == config.Screen;
                item.Click += delegate { ApplyScreen(index); };
                screens.DropDownItems.Add(item);
            }
            if (all.Length <= 1)
                screens.Enabled = false;
            menu.Items.Add(screens);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem openFolder = new ToolStripMenuItem(
                "Открыть папку моделей");
            string dir = profile.Dir;
            openFolder.Click += delegate
            {
                try
                {
                    Process.Start("explorer.exe", "\"" + dir + "\"");
                }
                catch
                {
                }
            };
            menu.Items.Add(openFolder);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exit = new ToolStripMenuItem("Выход");
            exit.Click += delegate { ExitThread(); };
            menu.Items.Add(exit);
        }

        private void ApplyScale(double value)
        {
            if (pet == null)
                return;
            pet.SetScale(value);
            try
            {
                config.Save();
            }
            catch
            {
            }
        }

        private void ApplyScreen(int index)
        {
            if (pet == null)
                return;
            pet.SetScreen(index);
            try
            {
                config.Save();
            }
            catch
            {
            }
        }

        private void SwitchProfile(string jsonPath)
        {
            Cursor previous = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                PetProfile newProfile = PetProfile.Load(jsonPath, "");
                PetProfile oldProfile = profile;

                profile = newProfile;
                pet.LoadProfile(newProfile);

                tray.Text = TrayText(newProfile.Name);
                UpdateTrayIcon();

                config.Profile = newProfile.Dir;
                config.Pet = newProfile.FileName;
                try
                {
                    config.Save();
                }
                catch
                {
                }

                if (oldProfile != null && oldProfile.Sheet != null)
                {
                    try
                    {
                        oldProfile.Sheet.Dispose();
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Не удалось загрузить модель.\r\n\r\n" + ex.Message,
                    Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor.Current = previous;
            }
        }

        private void UpdateTrayIcon()
        {
            if (tray == null)
                return;

            IntPtr previousHandle = iconHandle;
            iconHandle = IntPtr.Zero;

            try
            {
                Bitmap bitmap = new Bitmap(32, 32);
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                    AnimClip clip = profile.Get("stand");
                    if (clip == null)
                        clip = profile.Get("walk");
                    int sourceY = (clip.Line - 1) * profile.FrameHeight;

                    g.DrawImage(profile.Sheet, new Rectangle(0, 0, 32, 32),
                        0, sourceY, profile.FrameWidth, profile.FrameHeight,
                        GraphicsUnit.Pixel);
                }

                IntPtr handle = bitmap.GetHicon();
                tray.Icon = Icon.FromHandle(handle);
                iconHandle = handle;
                bitmap.Dispose();
            }
            catch
            {
                tray.Icon = SystemIcons.Application;
            }

            if (previousHandle != IntPtr.Zero)
            {
                try
                {
                    Native.DestroyIcon(previousHandle);
                }
                catch
                {
                }
            }
        }

        private static string TrayText(string name)
        {
            string text = "Give Pet: " + name;
            if (text.Length > 63)
                text = text.Substring(0, 63);
            return text;
        }

        protected override void ExitThreadCore()
        {
            Cleanup();
            base.ExitThreadCore();
        }

        private void Cleanup()
        {
            if (cleaned)
                return;
            cleaned = true;

            try
            {
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.Dispose();
                    tray = null;
                }
            }
            catch
            {
            }

            try
            {
                if (pet != null)
                {
                    pet.Dispose();
                    pet = null;
                }
            }
            catch
            {
            }

            try
            {
                if (menu != null)
                {
                    menu.Dispose();
                    menu = null;
                }
            }
            catch
            {
            }

            if (iconHandle != IntPtr.Zero)
            {
                try
                {
                    Native.DestroyIcon(iconHandle);
                }
                catch
                {
                }
                iconHandle = IntPtr.Zero;
            }

            try
            {
                if (profile != null && profile.Sheet != null)
                    profile.Sheet.Dispose();
            }
            catch
            {
            }
        }
    }
}
