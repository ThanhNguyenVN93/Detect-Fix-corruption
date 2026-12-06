using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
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
        private static readonly Regex KbIdPattern = new Regex(@"^KB\d+$", RegexOptions.Compiled);
        private static bool? _cachedIsWin11_24H2;

        public Form1()
        {
            InitializeComponent();
        }

        private static bool IsWin11_24H2_OrNewer()
        {
            if (_cachedIsWin11_24H2.HasValue)
                return _cachedIsWin11_24H2.Value;

            try
            {
                const string keyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.OpenSubKey(keyPath))
                {
                    if (key != null)
                    {
                        object currentBuildObj = key.GetValue("CurrentBuild");
                        if (currentBuildObj != null && int.TryParse(currentBuildObj.ToString(), out int buildNumber))
                        {
                            _cachedIsWin11_24H2 = buildNumber >= 26100;
                            return _cachedIsWin11_24H2.Value;
                        }
                    }
                }
            }
            catch
            {
                // Return false safely if registry read fails
            }

            _cachedIsWin11_24H2 = false;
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
                MessageBox.Show(
                    "Current OS is not Windows 11 24H2 or newer!",
                    "ERROR!",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Stop);
                Application.Exit();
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
                MessageBox.Show("Please enter a KB identifier!", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtKbInput.Focus();
                return;
            }

            string upper = input.ToUpperInvariant();
            string kbID = upper.StartsWith("KB", StringComparison.Ordinal) ? upper : "KB" + upper;
            if (!KbIdPattern.IsMatch(kbID))
            {
                MessageBox.Show("Invalid KB identifier format (expected e.g. KB5062553).", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                if (IsDisposed)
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
                if (IsDisposed)
                    return;

                lblStatus.Text = "❌ Check failed.";
                lblStatus.ForeColor = Color.Red;
                btnFix.Enabled = false;
                MessageBox.Show("WMI Error: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed)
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
            {
                return results.Count > 0;
            }
        }

        private void timer1_Tick(object sender, EventArgs e)
        {
            this.Text = "Win11 KB Checker - " + DateTime.Now.ToString("HH:mm:ss");
        }

        private static string GetPowerShellPath()
        {
            string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string systemDir = (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess)
                ? "Sysnative"
                : "System32";
            string fullPath = Path.Combine(windowsDir, systemDir, "WindowsPowerShell", "v1.0", "powershell.exe");
            return File.Exists(fullPath) ? fullPath : "powershell.exe";
        }

        private static void RunPowerShell(string command)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = GetPowerShellPath(),
                // App manifest already enforces requireAdministrator; no runas verb needed
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -NonInteractive -Command \"{command}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var stdout = new StringBuilder();
            using (Process process = Process.Start(psi))
            {
                if (process == null)
                    throw new InvalidOperationException("Failed to start powershell.exe.");

                process.OutputDataReceived += (s, e) =>
                {
                    if (e.Data != null)
                        stdout.AppendLine(e.Data);
                };
                process.BeginOutputReadLine();

                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    string details = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : stdout.ToString().Trim();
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
                string systemAppsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SystemApps");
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

                if (IsDisposed)
                    return;

                lblStatus.Text = "✅ Repair completed. Restart PC.";
                lblStatus.ForeColor = Color.Green;
                MessageBox.Show("All repair commands completed successfully!", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                if (IsDisposed)
                    return;

                lblStatus.Text = "❌ Repair failed.";
                lblStatus.ForeColor = Color.Red;
                MessageBox.Show("An error occurred: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed)
                {
                    btnFix.Enabled = true;
                    btnFix.Text = "Fix";
                    btnCheck.Enabled = true;
                }
            }
        }
    }
}
