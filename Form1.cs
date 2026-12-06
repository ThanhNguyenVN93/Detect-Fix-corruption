using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace fmrkbremove
{
    public partial class Form1 : Form
    {
        private static readonly Regex KbIdPattern = new Regex(@"\AKB[0-9]+\z", RegexOptions.Compiled);
        private static readonly Lazy<bool> CachedIsWin11_24H2 = new Lazy<bool>(CheckIsWin11_24H2_OrNewer);

        public Form1()
        {
            InitializeComponent();
        }

        internal static bool IsWin11_24H2_OrNewer()
        {
            return CachedIsWin11_24H2.Value;
        }

        internal static void ShowUnsupportedOsError(IWin32Window owner = null)
        {
            const string message = "Current OS is not Windows 11 24H2 or newer!";
            const string caption = "ERROR!";
            if (owner != null)
            {
                MessageBox.Show(owner, message, caption, MessageBoxButtons.OK, MessageBoxIcon.Stop);
            }
            else
            {
                MessageBox.Show(message, caption, MessageBoxButtons.OK, MessageBoxIcon.Stop);
            }
        }

        private static bool CheckIsWin11_24H2_OrNewer()
        {
            try
            {
                const string keyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.OpenSubKey(keyPath))
                {
                    if (key != null)
                    {
                        object currentBuildObj = key.GetValue("CurrentBuild") ?? key.GetValue("CurrentBuildNumber");
                        if (currentBuildObj != null &&
                            int.TryParse(currentBuildObj.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int buildNumber))
                        {
                            return buildNumber >= 26100;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Return false safely if registry read fails
            }

            return false;
        }

        private void Form1_Load(object sender, EventArgs e)
        {
            this.Text = "Win11 KB Checker";
            this.AcceptButton = btnCheck;
            this.lblStatus.Text = string.Empty;

            if (!IsWin11_24H2_OrNewer())
            {
                timer1.Stop();
                ShowUnsupportedOsError(this);
                if (IsHandleCreated)
                {
                    BeginInvoke(new Action(Close));
                }
                else
                {
                    Close();
                }
                return;
            }

            btnCheck.PerformClick();
        }

        private async void btnCheck_Click(object sender, EventArgs e)
        {
            if (!btnCheck.Enabled)
                return;

            string input = txtKbInput.Text.Trim();
            if (string.IsNullOrEmpty(input))
            {
                MessageBox.Show(this, "Please enter a KB identifier!", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtKbInput.Focus();
                return;
            }

            string upper = input.ToUpperInvariant();
            string kbID = upper.StartsWith("KB", StringComparison.Ordinal) ? upper : "KB" + upper;
            if (!KbIdPattern.IsMatch(kbID))
            {
                MessageBox.Show(this, "Invalid KB identifier format (expected e.g. KB5062553).", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtKbInput.Focus();
                return;
            }

            lblStatus.Text = "Checking " + kbID + "...";
            lblStatus.ForeColor = Color.Blue;
            btnCheck.Enabled = false;
            btnFix.Enabled = false;

            try
            {
                bool isInstalled = await Task.Run(() => CheckKB(kbID));
                if (IsDisposed || Disposing)
                    return;

                if (isInstalled)
                {
                    lblStatus.Text = $"✅ {kbID} is installed.";
                    lblStatus.ForeColor = Color.Green;
                    btnFix.Enabled = true;
                }
                else
                {
                    lblStatus.Text = $"❌ {kbID} not found.";
                    lblStatus.ForeColor = Color.Red;
                    btnFix.Enabled = false;
                }
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing)
                    return;

                lblStatus.Text = "❌ Check failed.";
                lblStatus.ForeColor = Color.Red;
                btnFix.Enabled = false;
                MessageBox.Show(this, "WMI Error: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    btnCheck.Enabled = true;
                }
            }
        }

        private static bool CheckKB(string hotFixID)
        {
            // Escape WQL string literal special characters for defense-in-depth
            string safeID = hotFixID.Replace("\\", "\\\\").Replace("'", "\\'");
            string query = $"SELECT HotFixID FROM Win32_QuickFixEngineering WHERE HotFixID = '{safeID}'";

            using (var searcher = new ManagementObjectSearcher(query))
            using (var results = searcher.Get())
            using (var enumerator = results.GetEnumerator())
            {
                return enumerator.MoveNext();
            }
        }

        private void timer1_Tick(object sender, EventArgs e)
        {
            this.Text = "Win11 KB Checker - " + DateTime.Now.ToString("HH:mm:ss");
        }

        private static string GetWindowsDirectory()
        {
            string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrWhiteSpace(windowsDir) || !Path.IsPathRooted(windowsDir))
                throw new DirectoryNotFoundException("Unable to locate the Windows directory.");

            return windowsDir;
        }

        private static string GetPowerShellPath()
        {
            string windowsDir = GetWindowsDirectory();
            string systemDir = (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess)
                ? "Sysnative"
                : "System32";
            string fullPath = Path.Combine(windowsDir, systemDir, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Windows PowerShell executable not found: {fullPath}", fullPath);

            return fullPath;
        }

        private static void RunPowerShell(string command)
        {
            string encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));

            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = GetPowerShellPath(),
                // App manifest already enforces requireAdministrator; no runas verb needed
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -NonInteractive -EncodedCommand {encodedCommand}",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var outputLock = new object();
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            using (Process process = Process.Start(psi))
            {
                if (process == null)
                    throw new InvalidOperationException("Failed to start powershell.exe.");

                process.OutputDataReceived += (s, e) =>
                {
                    if (e.Data != null)
                    {
                        lock (outputLock)
                        {
                            stdout.AppendLine(e.Data);
                        }
                    }
                };
                process.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null)
                    {
                        lock (outputLock)
                        {
                            stderr.AppendLine(e.Data);
                        }
                    }
                };

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    string errText;
                    string outText;
                    lock (outputLock)
                    {
                        errText = stderr.ToString().Trim();
                        outText = stdout.ToString().Trim();
                    }

                    string details = !string.IsNullOrEmpty(errText) ? errText : outText;
                    string suffix = string.IsNullOrEmpty(details) ? string.Empty : $": {details}";
                    throw new InvalidOperationException($"PowerShell exited with code {process.ExitCode}{suffix}");
                }
            }
        }

        private async void btnFix_Click(object sender, EventArgs e)
        {
            if (!btnFix.Enabled)
                return;

            btnFix.Enabled = false;
            btnFix.Text = "Fixing...";
            btnCheck.Enabled = false;
            lblStatus.Text = "Applying repair...";
            lblStatus.ForeColor = Color.Blue;

            try
            {
                string systemAppsDir = Path.Combine(GetWindowsDirectory(), "SystemApps");
                string[] manifestPaths =
                {
                    Path.Combine(systemAppsDir, @"MicrosoftWindows.Client.CBS_cw5n1h2txyewy\appxmanifest.xml"),
                    Path.Combine(systemAppsDir, @"Microsoft.UI.Xaml.CBS_8wekyb3d8bbwe\appxmanifest.xml"),
                    Path.Combine(systemAppsDir, @"MicrosoftWindows.Client.Core_cw5n1h2txyewy\appxmanifest.xml")
                };

                await Task.Run(() =>
                {
                    foreach (string manifestPath in manifestPaths)
                    {
                        if (!File.Exists(manifestPath))
                            throw new FileNotFoundException($"Required package manifest not found: {manifestPath}", manifestPath);

                        string psPath = manifestPath.Replace("'", "''");
                        RunPowerShell($"Add-AppxPackage -Register -Path '{psPath}' -DisableDevelopmentMode -ErrorAction Stop");
                    }
                });

                if (IsDisposed || Disposing)
                    return;

                lblStatus.Text = "✅ Repair completed. Restart PC.";
                lblStatus.ForeColor = Color.Green;
                MessageBox.Show(this, "All repair commands completed successfully!", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing)
                    return;

                lblStatus.Text = "❌ Repair failed.";
                lblStatus.ForeColor = Color.Red;
                MessageBox.Show(this, "An error occurred: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    btnFix.Enabled = true;
                    btnFix.Text = "Fix";
                    btnCheck.Enabled = true;
                }
            }
        }
    }
}
