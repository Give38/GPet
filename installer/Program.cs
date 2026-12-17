using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GivePet.Setup
{
    static class Program
    {
        public const string AppName = "Give Pet";
        public const string AppVersion = "0.3.1a";
        public const string Publisher = "Give38";
        public const string ExeName = "GPet.exe";
        public const string UninstallerName = "uninstall.exe";

        public static string DefaultInstallDir
        {
            get
            {
                // Если приложение уже установлено — обновляем ту же папку.
                string location = RegisteredInstallDir();
                if (!string.IsNullOrEmpty(location) && Directory.Exists(location))
                    return location;

                return Path.Combine(
                    Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData),
                    Path.Combine("Programs", "GPet"));
            }
        }

        public static string AppPathIn(string dir)
        {
            return Path.Combine(dir, ExeName);
        }

        private static string RegisteredInstallDir()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Give Pet"))
                {
                    if (key != null)
                    {
                        string location = key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(location))
                            return location;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        // Полный путь без завершающего разделителя (корень диска не трогаем).
        private static string NormalizeDir(string dir)
        {
            dir = (dir ?? "").Trim();
            // «F:» — это не корень диска, а текущая папка на нём; чтобы такой
            // ввод не превращался в неожиданную установку рядом с setup,
            // считаем его корнем и отклоняем.
            if (dir.Length == 2 && dir[1] == ':')
                dir += Path.DirectorySeparatorChar;
            dir = Path.GetFullPath(dir);
            string root = Path.GetPathRoot(dir);
            if (!string.IsNullOrEmpty(root) && dir.Length > root.Length)
                dir = dir.TrimEnd(Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
            return dir;
        }

        // Корень диска, папка Windows и её подпапки — не место для установки.
        private static bool IsSafeTargetDir(string dir)
        {
            string full;
            try
            {
                full = NormalizeDir(dir);
            }
            catch
            {
                return false;
            }

            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
                return false;
            string rootTrimmed = root.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            string fullTrimmed = full.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (string.Equals(fullTrimmed, rootTrimmed,
                    StringComparison.OrdinalIgnoreCase))
                return false;

            string windows = Environment.GetFolderPath(
                Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(windows))
            {
                string w = NormalizeDir(windows);
                if (string.Equals(full, w, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(w + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }

        private static bool IsInstallFolder(string dir)
        {
            try
            {
                return File.Exists(Path.Combine(dir, ExeName)) ||
                       File.Exists(Path.Combine(dir, UninstallerName));
            }
            catch
            {
                return false;
            }
        }

        // Закрываем только ту копию, которая запущена из обновляемой папки:
        // иначе установка поверх работающего приложения не сможет заменить exe.
        private static void StopRunningApp(string appPath)
        {
            string full = Path.GetFullPath(appPath);
            Process[] running;
            try
            {
                running = Process.GetProcessesByName(
                    Path.GetFileNameWithoutExtension(full));
            }
            catch
            {
                return;
            }

            for (int i = 0; i < running.Length; i++)
            {
                Process process = running[i];
                try
                {
                    string path = process.MainModule.FileName;
                    if (!string.Equals(Path.GetFullPath(path), full,
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch
                {
                }
                finally
                {
                    try
                    {
                        process.Dispose();
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static string StartMenuDir
        {
            get
            {
                return Environment.GetFolderPath(
                    Environment.SpecialFolder.Programs);
            }
        }

        private static string DesktopDir
        {
            get
            {
                return Environment.GetFolderPath(
                    Environment.SpecialFolder.DesktopDirectory);
            }
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool uninstall = false;
            bool silent = false;
            string targetDir = null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string lower = arg.ToLowerInvariant();
                if (lower == "/uninstall" || lower == "-uninstall" || lower == "/u")
                    uninstall = true;
                else if (lower == "/silent" || lower == "-silent" || lower == "/s")
                    silent = true;
                else if (lower.StartsWith("/dir=") || lower.StartsWith("-dir="))
                {
                    string value = arg.Substring(5).Trim('"', ' ');
                    if (value.Length > 0)
                        targetDir = value;
                }
            }

            // Копия установщика в папке установки называется uninstall.exe:
            // запуск такого файла без ключей — это удаление, а не установка.
            string selfName = Path.GetFileName(Application.ExecutablePath);
            if (string.Equals(selfName, UninstallerName,
                    StringComparison.OrdinalIgnoreCase))
                uninstall = true;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                if (uninstall)
                {
                    Uninstall(silent);
                    return;
                }
                if (silent)
                {
                    string dir = targetDir;
                    if (string.IsNullOrEmpty(dir))
                        dir = DefaultInstallDir;
                    Install(dir, false, false, true);
                    return;
                }
                Application.Run(new SetupForm());
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    MessageBox.Show("Ошибка:\r\n\r\n" + ex.Message, AppName,
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        public static void Install(string dir, bool autostart,
            bool desktopShortcut, bool keepAutostart)
        {
            dir = NormalizeDir(dir);
            if (!IsSafeTargetDir(dir))
                throw new InvalidOperationException(
                    "Нельзя устанавливать Give Pet в корень диска или " +
                    "в системную папку Windows. Выберите другую папку.");
            Directory.CreateDirectory(dir);

            string appPath = AppPathIn(dir);
            StopRunningApp(appPath);
            ExtractResource(ExeName, appPath, true);

            // README рядом с приложением не нужен (в т.ч. остался от старых версий).
            try
            {
                string readme = Path.Combine(dir, "README.md");
                if (File.Exists(readme))
                    File.Delete(readme);
            }
            catch
            {
            }

            Directory.CreateDirectory(Path.Combine(dir, "models"));

            string uninstaller = Path.Combine(dir, UninstallerName);
            string self = Application.ExecutablePath;
            if (!string.Equals(Path.GetFullPath(self),
                    Path.GetFullPath(uninstaller),
                    StringComparison.OrdinalIgnoreCase))
                File.Copy(self, uninstaller, true);

            CreateShortcut(Path.Combine(StartMenuDir, AppName + ".lnk"),
                appPath, dir);
            if (desktopShortcut)
                CreateShortcut(Path.Combine(DesktopDir, AppName + ".lnk"),
                    appPath, dir);

            SetAutostart(keepAutostart ? IsAutostartEnabled() : autostart,
                appPath);
            WriteUninstallEntry(uninstaller, dir, appPath);
        }

        public static bool IsAutostartEnabled()
        {
            try
            {
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    return run != null &&
                        run.GetValue(AppName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void Uninstall(bool silent)
        {
            // uninstall.exe может быть запущен из самой папки установки, а
            // setup с ключом /uninstall — откуда угодно. Поэтому сначала
            // берём папку из реестра и только потом смотрим рядом с собой.
            string dir = RegisteredInstallDir();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                dir = Path.GetDirectoryName(Application.ExecutablePath);
            try
            {
                dir = NormalizeDir(dir);
            }
            catch
            {
                dir = null;
            }

            bool safe = !string.IsNullOrEmpty(dir) &&
                        IsSafeTargetDir(dir) && IsInstallFolder(dir);
            if (!safe)
            {
                if (!silent)
                {
                    MessageBox.Show(
                        "Не удалось найти папку установки Give Pet.\r\n\r\n" +
                        "Записи программы будут удалены, файлы не тронуты.",
                        AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                RemoveRegistration();
                return;
            }

            if (!silent)
            {
                DialogResult answer = MessageBox.Show(
                    "Удалить Give Pet?\r\n\r\nВсе файлы в папке установки, " +
                    "включая модели, будут удалены.",
                    AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                    return;
            }

            // Закрываем только копию из удаляемой папки, а не любой GPet.exe
            // (рядом может работать отдельная сборка разработчика).
            StopRunningApp(AppPathIn(dir));

            RemoveRegistration();

            if (!silent)
            {
                MessageBox.Show("Give Pet удалён.", AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            DeleteInstallFolder(dir);
        }

        private static void RemoveRegistration()
        {
            SetAutostart(false, "");

            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Give Pet",
                    false);
            }
            catch
            {
            }

            DeleteFile(Path.Combine(StartMenuDir, AppName + ".lnk"));
            DeleteFile(Path.Combine(DesktopDir, AppName + ".lnk"));
        }

        private static void DeleteInstallFolder(string dir)
        {
            string script = Path.Combine(Path.GetTempPath(),
                "gpet-uninstall.cmd");

            // Путь передаём аргументом, а не вписываем в файл: так он не
            // зависит от кодовой страницы cmd и переживает кириллицу.
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("ping 127.0.0.1 -n 3 > nul");
            sb.AppendLine("set tries=0");
            sb.AppendLine(":retry");
            sb.AppendLine("rmdir /s /q \"%~1\" >nul 2>&1");
            sb.AppendLine("if not exist \"%~1\" goto done");
            sb.AppendLine("set /a tries+=1");
            sb.AppendLine("if %tries% GEQ 15 goto done");
            sb.AppendLine("ping 127.0.0.1 -n 2 >nul");
            sb.AppendLine("goto retry");
            sb.AppendLine(":done");
            sb.AppendLine("del \"%~f0\"");

            File.WriteAllText(script, sb.ToString(), Encoding.ASCII);

            ProcessStartInfo info = new ProcessStartInfo("cmd.exe",
                "/c \"\"" + script + "\" \"" + dir + "\"\"");
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(info);
        }

        private static void DeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }

        private static void ExtractResource(string name, string path, bool required)
        {
            Stream source = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream(name);
            if (source == null)
            {
                if (required)
                    throw new InvalidOperationException(
                        "В установщике отсутствует файл " + name + ".");
                return;
            }

            using (source)
            {
                string temp = path + ".tmp";
                using (FileStream target = new FileStream(temp, FileMode.Create,
                    FileAccess.Write))
                {
                    source.CopyTo(target);
                }

                // Файл мог остаться занятым (антивирус, только что
                // закрытое приложение) — пробуем заменить несколько раз.
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Delete(path);
                        File.Move(temp, path);
                        return;
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        if (attempt == 3)
                            throw new IOException(
                                "Не удалось заменить " + Path.GetFileName(path) +
                                ". Закройте Give Pet и повторите установку.", ex);
                    }
                    catch (IOException)
                    {
                        if (attempt == 3)
                            throw;
                    }
                    System.Threading.Thread.Sleep(400);
                }
            }
        }

        private static void SetAutostart(bool enabled, string appPath)
        {
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (run == null)
                    return;
                if (enabled)
                    run.SetValue(AppName, "\"" + appPath + "\"");
                else
                    run.DeleteValue(AppName, false);
            }
        }

        private static void WriteUninstallEntry(string uninstaller,
            string dir, string appPath)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Give Pet"))
            {
                if (key == null)
                    return;
                key.SetValue("DisplayName", AppName);
                key.SetValue("DisplayVersion", AppVersion);
                key.SetValue("Publisher", Publisher);
                key.SetValue("InstallLocation", dir);
                key.SetValue("DisplayIcon", appPath + ",0");
                key.SetValue("UninstallString",
                    "\"" + uninstaller + "\" /uninstall");
                key.SetValue("QuietUninstallString",
                    "\"" + uninstaller + "\" /uninstall /silent");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        private static void CreateShortcut(string shortcutPath,
            string targetPath, string workingDirectory)
        {
            object shell = Activator.CreateInstance(
                Type.GetTypeFromProgID("WScript.Shell"));
            if (shell == null)
                return;

            object shortcut = shell.GetType().InvokeMember("CreateShortcut",
                BindingFlags.InvokeMethod, null, shell,
                new object[] { shortcutPath });
            Type type = shortcut.GetType();
            type.InvokeMember("TargetPath", BindingFlags.SetProperty, null,
                shortcut, new object[] { targetPath });
            type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null,
                shortcut, new object[] { workingDirectory });
            type.InvokeMember("IconLocation", BindingFlags.SetProperty, null,
                shortcut, new object[] { targetPath + ",0" });
            type.InvokeMember("Description", BindingFlags.SetProperty, null,
                shortcut, new object[] { AppName });
            type.InvokeMember("Save", BindingFlags.InvokeMethod, null,
                shortcut, null);

            Marshal.ReleaseComObject(shortcut);
            Marshal.ReleaseComObject(shell);
        }
    }

    sealed class SetupForm : Form
    {
        private readonly CheckBox autostart;
        private readonly CheckBox desktopShortcut;
        private readonly CheckBox launch;
        private readonly Button install;
        private readonly Button cancel;
        private readonly Label status;
        private readonly TextBox pathBox;

        public SetupForm()
        {
            Text = Program.AppName;
            ClientSize = new Size(470, 300);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);

            Label title = new Label();
            title.Text = "Give Pet";
            title.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            title.SetBounds(24, 18, 420, 34);
            Controls.Add(title);

            Label subtitle = new Label();
            subtitle.Text = "Спрайтовый питомец на панели задач Windows";
            subtitle.ForeColor = Color.FromArgb(90, 90, 90);
            subtitle.SetBounds(26, 52, 420, 20);
            Controls.Add(subtitle);

            Label pathLabel = new Label();
            pathLabel.Text = "Папка установки:";
            pathLabel.SetBounds(26, 84, 300, 20);
            Controls.Add(pathLabel);

            pathBox = new TextBox();
            pathBox.Text = Program.DefaultInstallDir;
            pathBox.SetBounds(26, 104, 350, 23);
            Controls.Add(pathBox);

            Button browse = new Button();
            browse.Text = "Обзор...";
            browse.SetBounds(384, 103, 84, 25);
            browse.Click += delegate { BrowseInstallDir(); };
            Controls.Add(browse);

            Label note = new Label();
            note.Text = "Модели в установщик не входят: после установки положите " +
                "файлы модели\r\n(*.json и *.png) в папку models.";
            note.ForeColor = Color.FromArgb(120, 120, 120);
            note.SetBounds(26, 134, 430, 34);
            Controls.Add(note);

            autostart = new CheckBox();
            autostart.Text = "Запускать при входе в Windows";
            autostart.SetBounds(26, 166, 320, 22);
            // При обновлении сохраняем уже включённый автозапуск.
            autostart.Checked = Program.IsAutostartEnabled();
            Controls.Add(autostart);

            desktopShortcut = new CheckBox();
            desktopShortcut.Text = "Создать ярлык на рабочем столе";
            desktopShortcut.Checked = true;
            desktopShortcut.SetBounds(26, 190, 320, 22);
            Controls.Add(desktopShortcut);

            launch = new CheckBox();
            launch.Text = "Запустить Give Pet";
            launch.Checked = true;
            launch.SetBounds(26, 214, 320, 22);
            Controls.Add(launch);

            status = new Label();
            status.SetBounds(26, 258, 200, 20);
            status.ForeColor = Color.FromArgb(90, 90, 90);
            Controls.Add(status);

            install = new Button();
            install.Text = "Установить";
            install.SetBounds(256, 252, 100, 30);
            install.Click += OnInstall;
            Controls.Add(install);

            cancel = new Button();
            cancel.Text = "Отмена";
            cancel.SetBounds(366, 252, 80, 30);
            cancel.Click += delegate { Close(); };
            Controls.Add(cancel);

            AcceptButton = install;
            CancelButton = cancel;
        }

        private void BrowseInstallDir()
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Куда установить Give Pet";
                dialog.SelectedPath = pathBox.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    pathBox.Text = dialog.SelectedPath;
            }
        }

        private void OnInstall(object sender, EventArgs e)
        {
            string dir = pathBox.Text.Trim();
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show("Укажите папку установки.", Program.AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            install.Enabled = false;
            cancel.Enabled = false;
            status.Text = "Установка...";
            Application.DoEvents();

            try
            {
                Program.Install(dir, autostart.Checked, desktopShortcut.Checked,
                    false);
                status.Text = "Готово";
                MessageBox.Show(
                    "Give Pet установлен.",
                    Program.AppName, MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                if (launch.Checked)
                {
                    try
                    {
                        Process.Start(Program.AppPathIn(dir));
                    }
                    catch
                    {
                    }
                }
                Close();
            }
            catch (Exception ex)
            {
                status.Text = "";
                install.Enabled = true;
                cancel.Enabled = true;
                MessageBox.Show(
                    "Не удалось установить:\r\n\r\n" + ex.Message,
                    Program.AppName, MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
    }
}
