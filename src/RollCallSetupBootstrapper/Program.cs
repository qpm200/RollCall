using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Forms;

namespace RollCallSetupBootstrapper
{
    internal static class Program
    {
        private const string MainExeName = "随机点名助手.exe";

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                string selfPath = Assembly.GetExecutingAssembly().Location;

                // CI / developer helper: --extract-only <dir> verifies SHA-256 & SFX extraction without launching UI
                if (args.Length >= 2 && string.Equals(args[0], "--extract-only", StringComparison.OrdinalIgnoreCase))
                {
                    if (!SfxOverlay.TryExtractPayload(selfPath, args[1]))
                    {
                        return 2;
                    }

                    return File.Exists(Path.Combine(args[1], MainExeName)) ? 0 : 3;
                }

                string secureStagingRoot = CreateAdminRestrictedStagingDirectory();
                try
                {
                    if (!SfxOverlay.TryExtractPayload(selfPath, secureStagingRoot))
                    {
                        MessageBox.Show(
                            "安装程序负载缺失或已损坏，请重新下载完整安装包。",
                            "随机点名助手 安装向导",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                        return 2;
                    }

                    string setupExe = Path.Combine(secureStagingRoot, MainExeName);
                    if (!File.Exists(setupExe))
                    {
                        MessageBox.Show(
                            "未找到主程序入口文件，请重新下载完整安装包。",
                            "随机点名助手 安装向导",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                        return 3;
                    }

                    string updateArg = string.Empty;
                    for (int i = 0; i + 1 < args.Length; i++)
                    {
                        if (string.Equals(args[i], "--update", StringComparison.OrdinalIgnoreCase))
                        {
                            string rawDir = (args[i + 1] ?? string.Empty).Trim().TrimEnd('\\', '/');
                            if (rawDir.Length > 0 && rawDir.IndexOf('"') < 0)
                            {
                                updateArg = " --update \"" + rawDir + "\"";
                            }

                            break;
                        }
                    }

                    string normalizedRoot = secureStagingRoot.TrimEnd('\\');
                    var psi = new ProcessStartInfo
                    {
                        FileName = setupExe,
                        Arguments = "--setup --payload \"" + normalizedRoot + "\"" + updateArg,
                        WorkingDirectory = normalizedRoot,
                        UseShellExecute = false
                    };

                    using (Process proc = Process.Start(psi))
                    {
                        if (proc != null)
                        {
                            proc.WaitForExit();
                            return proc.ExitCode;
                        }
                    }

                    return 0;
                }
                finally
                {
                    try
                    {
                        if (Directory.Exists(secureStagingRoot))
                        {
                            Directory.Delete(secureStagingRoot, recursive: true);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "启动安装向导失败：\n" + ex.Message,
                    "随机点名助手 安装向导",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }
        }

        /// <summary>
        /// Creates a fresh staging directory restricted to SYSTEM and Administrators so non-elevated
        /// processes cannot tamper with extracted DLLs prior to launching the elevated setup host.
        /// Fails closed when elevated rather than silently falling back to user-writable %TEMP%.
        /// </summary>
        private static string CreateAdminRestrictedStagingDirectory()
        {
            string baseDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "RollCallSetup");
            string stagingDir = Path.Combine(baseDir, "stage-" + Guid.NewGuid().ToString("N"));
            bool isAdmin = IsRunningAsAdministrator();

            try
            {
                DirectorySecurity security = BuildAdminOnlyDirectorySecurity();

                if (Directory.Exists(baseDir))
                {
                    if ((File.GetAttributes(baseDir) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new IOException("Refusing to stage installer into a reparse point directory: " + baseDir);
                    }

                    Directory.SetAccessControl(baseDir, security);
                }
                else
                {
                    Directory.CreateDirectory(baseDir, security);
                }

                Directory.CreateDirectory(stagingDir, security);
                return stagingDir;
            }
            catch (Exception ex)
            {
                if (isAdmin)
                {
                    throw new IOException("无法创建仅管理员可写的安装暂存目录，已中止以保障安全：" + ex.Message, ex);
                }

                // Only allow %TEMP% fallback when explicitly running non-elevated (e.g. dev/CI without UAC)
                string fallback = Path.Combine(Path.GetTempPath(), "RollCallSetup-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }

        private static bool IsRunningAsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private static DirectorySecurity BuildAdminOnlyDirectorySecurity()
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

            security.AddAccessRule(new FileSystemAccessRule(
                admins,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                system,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            return security;
        }
    }
}
