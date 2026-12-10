using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GivePet.Setup
{
    static class Program
    {
        public const string AppName = "Give Pet";
        public const string AppVersion = "0.0.1";
        public const string Publisher = "Give38";
        public const string ExeName = "GPet.exe";
        public const string UninstallerName = "uninstall.exe";

        public static string InstallDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData),
                    Path.Combine("Programs", "GPet"));
            }
        }

        public static string AppPath
        {
            get { return Path.Combine(InstallDir, ExeName); }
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
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i].ToLowerInvariant();
                if (arg == "/uninstall" || arg == "-uninstall" || arg == "/u")
                    uninstall = true;
                else if (arg == "/silent" || arg == "-silent" || arg == "/s")
                    silent = true;
            }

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
                    Install(false, false);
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

        public static void Install(bool autostart, bool desktopShortcut)
        {
            Directory.CreateDirectory(InstallDir);
            ExtractResource(ExeName, AppPath, true);
            ExtractResource("README.md", Path.Combine(InstallDir, "README.md"),
                false);
            Directory.CreateDirectory(Path.Combine(InstallDir, "models"));

            string uninstaller = Path.Combine(InstallDir, UninstallerName);
            string self = Application.ExecutablePath;
            if (!string.Equals(Path.GetFullPath(self),
                    Path.GetFullPath(uninstaller),
                    StringComparison.OrdinalIgnoreCase))
                File.Copy(self, uninstaller, true);

            CreateShortcut(Path.Combine(StartMenuDir, AppName + ".lnk"),
                AppPath, InstallDir);
            if (desktopShortcut)
                CreateShortcut(Path.Combine(DesktopDir, AppName + ".lnk"),
                    AppPath, InstallDir);

            SetAutostart(autostart);
            WriteUninstallEntry(uninstaller);
        }

        public static void Uninstall(bool silent)
        {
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

            SetAutostart(false);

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

            string dir = InstallDir;
            ProcessStartInfo info = new ProcessStartInfo("cmd.exe",
                "/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"" + dir + "\"");
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(info);

            if (!silent)
            {
                MessageBox.Show("Give Pet удалён.", AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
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

        private static void SetAutostart(bool enabled)
        {
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (run == null)
                    return;
                if (enabled)
                    run.SetValue(AppName, "\"" + AppPath + "\"");
                else
                    run.DeleteValue(AppName, false);
            }
        }

        private static void WriteUninstallEntry(string uninstaller)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Give Pet"))
            {
                if (key == null)
                    return;
                key.SetValue("DisplayName", AppName + " " + AppVersion);
                key.SetValue("DisplayVersion", AppVersion);
                key.SetValue("Publisher", Publisher);
                key.SetValue("InstallLocation", InstallDir);
                key.SetValue("DisplayIcon", AppPath + ",0");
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

        public SetupForm()
        {
            Text = Program.AppName + " " + Program.AppVersion;
            ClientSize = new Size(470, 300);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);

            Label title = new Label();
            title.Text = "Give Pet " + Program.AppVersion;
            title.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            title.SetBounds(24, 18, 420, 34);
            Controls.Add(title);

            Label subtitle = new Label();
            subtitle.Text = "Спрайтовый питомец на панели задач Windows";
            subtitle.ForeColor = Color.FromArgb(90, 90, 90);
            subtitle.SetBounds(26, 52, 420, 20);
            Controls.Add(subtitle);

            Label path = new Label();
            path.Text = "Папка установки:\r\n" + Program.InstallDir;
            path.SetBounds(26, 84, 420, 34);
            Controls.Add(path);

            Label note = new Label();
            note.Text = "Модели в установщик не входят: после установки положите " +
                "файлы модели\r\n(*.json и *.png) в папку models.";
            note.ForeColor = Color.FromArgb(120, 120, 120);
            note.SetBounds(26, 122, 430, 34);
            Controls.Add(note);

            autostart = new CheckBox();
            autostart.Text = "Запускать при входе в Windows";
            autostart.SetBounds(26, 160, 320, 22);
            Controls.Add(autostart);

            desktopShortcut = new CheckBox();
            desktopShortcut.Text = "Создать ярлык на рабочем столе";
            desktopShortcut.Checked = true;
            desktopShortcut.SetBounds(26, 184, 320, 22);
            Controls.Add(desktopShortcut);

            launch = new CheckBox();
            launch.Text = "Запустить Give Pet";
            launch.Checked = true;
            launch.SetBounds(26, 208, 320, 22);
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

        private void OnInstall(object sender, EventArgs e)
        {
            install.Enabled = false;
            cancel.Enabled = false;
            status.Text = "Установка...";
            Application.DoEvents();

            try
            {
                Program.Install(autostart.Checked, desktopShortcut.Checked);
                status.Text = "Готово";
                MessageBox.Show(
                    "Give Pet " + Program.AppVersion + " установлен.",
                    Program.AppName, MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                if (launch.Checked)
                {
                    try
                    {
                        Process.Start(Program.AppPath);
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
