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
using Microsoft.Win32;

namespace TaskbarCompanion
{
    static class Program
    {
        public const string AppName = "Give Pet";
        public const string ShortName = "GPet";

        private static Mutex instanceMutex;

        // Отпускаем single-instance мьютекс перед запуском новой копии,
        // иначе перезапуск из меню сразу завершился бы.
        public static void ReleaseInstanceMutex()
        {
            Mutex mutex = instanceMutex;
            if (mutex == null)
                return;
            instanceMutex = null;
            try
            {
                mutex.ReleaseMutex();
            }
            catch
            {
            }
            try
            {
                mutex.Dispose();
            }
            catch
            {
            }
        }

        public static string Version
        {
            get
            {
                object[] attrs = typeof(Program).Assembly.GetCustomAttributes(
                    typeof(System.Reflection.AssemblyInformationalVersionAttribute),
                    false);
                if (attrs.Length > 0)
                    return ((System.Reflection.AssemblyInformationalVersionAttribute)
                        attrs[0]).InformationalVersion;
                return typeof(Program).Assembly.GetName().Version.ToString(3);
            }
        }

        [STAThread]
        static void Main()
        {
            bool createdNew;
            Mutex mutex = new Mutex(true, "Local\\GPet.SingleInstance",
                out createdNew);
            if (!createdNew)
            {
                // Мьютекс может существовать, но быть уже свободным —
                // например, сразу после «Перезапустить». Пробуем захватить
                // его без ожидания, иначе это действительно вторая копия.
                bool owned = false;
                try
                {
                    owned = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }
                if (!owned)
                {
                    mutex.Dispose();
                    return;
                }
            }

            using (mutex)
            {
                instanceMutex = mutex;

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

                    if (!config.AlwaysOnTop)
                        config.GameMode = false;

                    config.Profile = string.IsNullOrEmpty(profile.RootDir) ? profile.Dir : profile.RootDir;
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
        public bool WalkOnTaskbar = true;
        public bool AlwaysOnTop = true;
        public bool GameMode = false;
        public bool DragMonitors = true;
        public bool TravelAnimations = true;
        public bool WindowClimbing = true;
        public bool FollowWindowMonitors = false;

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
                        config.WalkOnTaskbar = JsonUtil.GetBool(root, "walkOnTaskbar", true);
                        config.AlwaysOnTop = JsonUtil.GetBool(root, "alwaysOnTop", true);
                        config.GameMode = JsonUtil.GetBool(root, "gameMode", false);
                        config.DragMonitors = JsonUtil.GetBool(root, "dragMonitors", true);
                        config.TravelAnimations = JsonUtil.GetBool(root,
                            "travelAnimations", true);
                        config.WindowClimbing = JsonUtil.GetBool(root,
                            "windowClimbing", true);
                        config.FollowWindowMonitors = JsonUtil.GetBool(root,
                            "followWindowMonitors", false);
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
                Screen.ToString(CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"walkOnTaskbar\": " +
                (WalkOnTaskbar ? "true" : "false") + ",");
            sb.AppendLine("  \"alwaysOnTop\": " +
                (AlwaysOnTop ? "true" : "false") + ",");
            sb.AppendLine("  \"gameMode\": " +
                (GameMode ? "true" : "false") + ",");
            sb.AppendLine("  \"dragMonitors\": " +
                (DragMonitors ? "true" : "false") + ",");
            sb.AppendLine("  \"travelAnimations\": " +
                (TravelAnimations ? "true" : "false") + ",");
            sb.AppendLine("  \"windowClimbing\": " +
                (WindowClimbing ? "true" : "false") + ",");
            sb.AppendLine("  \"followWindowMonitors\": " +
                (FollowWindowMonitors ? "true" : "false"));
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
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "models");
        }
    }

    sealed class CompanionContext : ApplicationContext
    {
        private readonly AppConfig config;
        private PetProfile profile;
        private LayeredPetWindow pet;
        private NotifyIcon tray;
        private ContextMenuStrip menu;
        private Icon appIcon;
        private bool cleaned;
        private System.Windows.Forms.Timer menuWatcher;

        public CompanionContext(AppConfig config, PetProfile profile)
        {
            this.config = config;
            this.profile = profile;

            appIcon = LoadAppIcon();

            pet = new LayeredPetWindow(profile, config);
            pet.RightClicked += ShowMenu;
            pet.SetWindowIcon(appIcon);

            menu = new ContextMenuStrip();
            menu.Opened += delegate
            {
                // Меню должно быть выше питомца: иначе он перекрывает
                // нижние пункты, и клики по ним не доходят.
                Native.SetWindowPos(menu.Handle, Native.HWND_TOPMOST,
                    0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE |
                    Native.SWP_NOACTIVATE);
            };
            menu.Opening += delegate
            {
                RebuildMenu();
                if (pet != null)
                    pet.Pause(true);
                StartMenuWatcher();
            };
            menu.Closed += delegate { if (pet != null) pet.Pause(false); };
            RebuildMenu();

            tray = new NotifyIcon();
            tray.ContextMenuStrip = menu;
            tray.Text = TrayText(profile.Name);
            tray.Icon = appIcon != null ? appIcon : SystemIcons.Application;
            tray.DoubleClick += delegate { if (pet != null) pet.Greet(); };
            tray.Visible = true;
        }

        private static Icon LoadAppIcon()
        {
            try
            {
                Stream stream = typeof(Program).Assembly
                    .GetManifestResourceStream("gpet.ico");
                if (stream == null)
                    return null;
                using (stream)
                {
                    return new Icon(stream);
                }
            }
            catch
            {
                return null;
            }
        }

        private void StartMenuWatcher()
        {
            if (menuWatcher == null)
            {
                menuWatcher = new System.Windows.Forms.Timer();
                menuWatcher.Interval = 100;
                menuWatcher.Tick += delegate { CheckMenuClose(); };
            }
            menuWatcher.Start();
        }

        private void CheckMenuClose()
        {
            // Меню показывается из окна без активации и не всегда
            // закрывается по клику снаружи — закрываем сами.
            if (menu == null || !menu.Visible)
            {
                if (menuWatcher != null)
                    menuWatcher.Stop();
                // Страховка: меню закрылось — снимаем паузу, даже если
                // событие Closed почему-то не пришло.
                if (pet != null)
                    pet.Pause(false);
                return;
            }

            bool buttonDown =
                (Native.GetAsyncKeyState(0x01) & 0x8000) != 0 ||
                (Native.GetAsyncKeyState(0x02) & 0x8000) != 0;

            if (buttonDown && !IsCursorOverMenu(menu))
            {
                if (menuWatcher != null)
                    menuWatcher.Stop();
                menu.Close();
            }
        }

        private static bool IsCursorOverMenu(ToolStripDropDown down)
        {
            if (down == null || !down.Visible)
                return false;

            if (down.Bounds.Contains(Cursor.Position))
                return true;

            for (int i = 0; i < down.Items.Count; i++)
            {
                ToolStripMenuItem item = down.Items[i] as ToolStripMenuItem;
                if (item != null && item.HasDropDownItems && item.DropDown.Visible)
                {
                    if (IsCursorOverMenu(item.DropDown))
                        return true;
                }
            }

            return false;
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

            ToolStripMenuItem header = new ToolStripMenuItem(
                "Give Pet " + Program.Version);
            header.Enabled = false;
            menu.Items.Add(header);

            ToolStripMenuItem modelHeader = new ToolStripMenuItem(profile.Name);
            modelHeader.Enabled = false;
            menu.Items.Add(modelHeader);

            ToolStripMenuItem models = new ToolStripMenuItem("Модель компаньона");
            List<ProfileEntry> entries = PetProfile.Discover(string.IsNullOrEmpty(profile.RootDir) ? profile.Dir : profile.RootDir);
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

            ToolStripMenuItem walkTaskbar = new ToolStripMenuItem(
                "Ходить по панели задач");
            walkTaskbar.Checked = config.WalkOnTaskbar;
            walkTaskbar.Click += delegate { ToggleWalkOnTaskbar(); };
            menu.Items.Add(walkTaskbar);

            ToolStripMenuItem zorder = new ToolStripMenuItem("Расположение компаньона");
            ToolStripMenuItem front = new ToolStripMenuItem(
                "Всегда впереди");
            front.Checked = config.AlwaysOnTop;
            front.Click += delegate { SetAlwaysOnTop(true); };
            zorder.DropDownItems.Add(front);

            ToolStripMenuItem back = new ToolStripMenuItem(
                "Всегда позади");
            back.Checked = !config.AlwaysOnTop;
            back.Click += delegate { SetAlwaysOnTop(false); };
            zorder.DropDownItems.Add(back);
            menu.Items.Add(zorder);

            ToolStripMenuItem game = new ToolStripMenuItem("Игровой режим");
            game.Checked = config.GameMode;
            game.Enabled = config.AlwaysOnTop;
            game.Click += delegate { ToggleGameMode(); };
            menu.Items.Add(game);

            ToolStripMenuItem interactivity = new ToolStripMenuItem(
                "Интерактивность");
            ToolStripMenuItem windowClimbing = new ToolStripMenuItem(
                "Лазать по окнам");
            windowClimbing.Checked = config.WindowClimbing;
            windowClimbing.Click += delegate { ToggleWindowClimbing(); };
            interactivity.DropDownItems.Add(windowClimbing);

            ToolStripMenuItem followWindowMonitors = new ToolStripMenuItem(
                "Переезжать с окном на другой монитор");
            followWindowMonitors.Checked = config.FollowWindowMonitors;
            followWindowMonitors.Click += delegate { ToggleFollowWindowMonitors(); };
            interactivity.DropDownItems.Add(followWindowMonitors);
            menu.Items.Add(interactivity);

            ToolStripMenuItem dragMonitors = new ToolStripMenuItem(
                "Перетаскивание между мониторами");
            dragMonitors.Checked = config.DragMonitors;
            dragMonitors.Click += delegate { ToggleDragMonitors(); };
            menu.Items.Add(dragMonitors);

            ToolStripMenuItem travelAnimations = new ToolStripMenuItem(
                "Промежуточные анимации");
            travelAnimations.Checked = config.TravelAnimations;
            travelAnimations.Click += delegate { ToggleTravelAnimations(); };
            menu.Items.Add(travelAnimations);

            ToolStripMenuItem autostart = new ToolStripMenuItem(
                "Запускать при старте Windows");
            autostart.Checked = IsAutostartEnabled();
            autostart.Click += delegate { ToggleAutostart(); };
            menu.Items.Add(autostart);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem openFolder = new ToolStripMenuItem(
                "Открыть папку моделей");
            string dir = string.IsNullOrEmpty(profile.RootDir) ? profile.Dir : profile.RootDir;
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

            ToolStripMenuItem updates = new ToolStripMenuItem(
                "Проверить обновления");
            updates.Click += delegate { CheckForUpdates(); };
            menu.Items.Add(updates);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem reset = new ToolStripMenuItem(
                "Сбросить состояние");
            reset.Click += delegate { ResetPetState(); };
            menu.Items.Add(reset);

            ToolStripMenuItem restart = new ToolStripMenuItem("Перезапустить");
            restart.Click += delegate { RestartApplication(); };
            menu.Items.Add(restart);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exit = new ToolStripMenuItem("Выход");
            exit.Click += delegate { ExitThread(); };
            menu.Items.Add(exit);
        }

        private void ResetPetState()
        {
            if (pet == null)
                return;
            pet.Pause(false);
            pet.ResetState();
        }

        private void RestartApplication()
        {
            try
            {
                string exe = Application.ExecutablePath;
                string dir = AppDomain.CurrentDomain.BaseDirectory;

                Program.ReleaseInstanceMutex();

                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = exe;
                info.WorkingDirectory = dir;
                info.UseShellExecute = true;
                Process.Start(info);
            }
            catch
            {
            }

            ExitThread();
        }

        private void ApplyScale(double value)
        {
            if (pet == null)
                return;
            pet.SetScale(value);
            SaveConfig();
        }

        private void ApplyScreen(int index)
        {
            if (pet == null)
                return;
            pet.SetScreen(index);
            SaveConfig();
        }

        private void ToggleWalkOnTaskbar()
        {
            config.WalkOnTaskbar = !config.WalkOnTaskbar;
            if (pet != null)
                pet.ApplyWalkOnTaskbarChange();
            SaveConfig();
        }

        private void SetAlwaysOnTop(bool on)
        {
            config.AlwaysOnTop = on;
            if (!on)
                config.GameMode = false;
            if (pet != null)
                pet.ApplySettings();
            SaveConfig();
        }

        private void ToggleGameMode()
        {
            config.GameMode = !config.GameMode;
            if (pet != null)
                pet.ApplySettings();
            SaveConfig();
        }

        private void ToggleDragMonitors()
        {
            config.DragMonitors = !config.DragMonitors;
            SaveConfig();
        }

        private void ToggleWindowClimbing()
        {
            config.WindowClimbing = !config.WindowClimbing;
            if (pet != null)
                pet.ApplyWindowClimbingChange();
            SaveConfig();
        }

        private void ToggleFollowWindowMonitors()
        {
            config.FollowWindowMonitors = !config.FollowWindowMonitors;
            SaveConfig();
        }

        private void ToggleTravelAnimations()
        {
            config.TravelAnimations = !config.TravelAnimations;
            SaveConfig();
        }

        private const string RunKeyPath =
            @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "Give Pet";

        private static bool IsAutostartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                {
                    return key != null && key.GetValue(RunValueName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        private void ToggleAutostart()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                        return;

                    if (IsAutostartEnabled())
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                    else
                    {
                        key.SetValue(RunValueName,
                            "\"" + Application.ExecutablePath + "\"");
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Не удалось изменить автозапуск.\r\n\r\n" + ex.Message,
                    Program.AppName, MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private void CheckForUpdates()
        {
            Cursor previous = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;

            try
            {
                UpdateInfo info = UpdateChecker.FindLatest();
                if (info == null || string.IsNullOrEmpty(info.Version))
                {
                    MessageBox.Show(
                        "Не удалось проверить обновления.",
                        Program.AppName, MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                if (!UpdateChecker.IsNewer(info.Version, Program.Version))
                {
                    MessageBox.Show(
                        "У вас последняя версия: " + Program.Version + ".",
                        Program.AppName, MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                DialogResult answer = MessageBox.Show(
                    "Доступна версия " + info.Version + " (у вас " +
                    Program.Version + ").\r\n\r\nОбновить сейчас?",
                    Program.AppName, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                    return;

                string file = UpdateChecker.Download(info);
                UpdateChecker.ApplyAndRestart(file, Application.ExecutablePath);
                ExitThread();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Не удалось проверить обновления.\r\n\r\n" + ex.Message,
                    Program.AppName, MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor.Current = previous;
            }
        }

        private void SaveConfig()
        {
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

                config.Profile = string.IsNullOrEmpty(newProfile.RootDir) ? newProfile.Dir : newProfile.RootDir;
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

            try
            {
                if (menuWatcher != null)
                {
                    menuWatcher.Stop();
                    menuWatcher.Dispose();
                    menuWatcher = null;
                }
            }
            catch
            {
            }

            if (appIcon != null)
            {
                try
                {
                    appIcon.Dispose();
                }
                catch
                {
                }
                appIcon = null;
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
