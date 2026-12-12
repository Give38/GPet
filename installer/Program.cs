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
        public const string AppVersion = "0.2.10";
        public const string Publisher = "Give38";
        public const string ExeName = "GPet.exe";
        public const string UninstallerName = "uninstall.exe";

        public static string DefaultInstallDir
        {
            get
            {
                // Если приложение уже установлено — обновляем ту же папку.
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Give Pet"))
                    {
                        if (key != null)
                        {
                            string location = key.GetValue("InstallLocation") as string;
                            if (!string.IsNullOrEmpty(location) &&
                                Directory.Exists(location))
                                return location;
                        }
                    }
                }
                catch
                {
                }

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
            dir = Path.GetFullPath(dir);
            Directory.CreateDirectory(dir);

            string appPath = AppPathIn(dir);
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

        private static bool IsAutostartEnabled()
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
            string dir = Path.GetDirectoryName(Application.ExecutablePath);

            if (!silent)
            {
                DialogResult answer = MessageBox.Show(
                    "Удалить Give Pet?\r\n\r\nВсе файлы в папке установки, " +
                    "включая модели, будут удалены.",
                    AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                    return;
            }

            Process[] running = Process.GetProcessesByName("GPet");
            for (int i = 0; i < running.Length; i++)
            {
                try
                {
                    running[i].Kill();
                }
                catch
                {
                }
            }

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

            if (!silent)
            {
                MessageBox.Show("Give Pet удалён.", AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            DeleteInstallFolder(dir);
        }

        private static void DeleteInstallFolder(string dir)
        {
            string script = Path.Combine(Path.GetTempPath(),
                "gpet-uninstall.cmd");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("ping 127.0.0.1 -n 3 > nul");
            sb.AppendLine("set tries=0");
            sb.AppendLine(":retry");
            sb.AppendLine("rmdir /s /q \"" + dir + "\" >nul 2>&1");
            sb.AppendLine("if not exist \"" + dir + "\" goto done");
            sb.AppendLine("set /a tries+=1");
            sb.AppendLine("if %tries% GEQ 15 goto done");
            sb.AppendLine("ping 127.0.0.1 -n 2 >nul");
            sb.AppendLine("goto retry");
            sb.AppendLine(":done");
            sb.AppendLine("del \"%~f0\"");

            File.WriteAllText(script, sb.ToString(), Encoding.Default);

            ProcessStartInfo info = new ProcessStartInfo("cmd.exe",
                "/c \"" + script + "\"");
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
                if (File.Exists(path))
                    File.Delete(path);
                File.Move(temp, path);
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
