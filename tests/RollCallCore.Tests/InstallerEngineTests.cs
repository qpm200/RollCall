#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RollCallApp.WinUI3.Setup;
using RollCallCore;
using Xunit;

namespace RollCallCore.Tests
{
    public sealed class InstallerEngineTests : IDisposable
    {
        private readonly string _tempRoot;

        public InstallerEngineTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "RollCallInstallerTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempRoot))
                {
                    Directory.Delete(_tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp test directory cleanup.
            }
        }

        private string CreateSamplePayload(string name = "payload")
        {
            string payloadDir = Path.Combine(_tempRoot, name);
            string assetsDir = Path.Combine(payloadDir, "Assets");
            Directory.CreateDirectory(assetsDir);

            File.WriteAllText(Path.Combine(payloadDir, InstallConstants.AppExeName), "FAKE_EXE_V1", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(payloadDir, "RollCallCore.dll"), "FAKE_CORE_V1", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(assetsDir, "app_icon.ico"), "FAKE_ICON", new UTF8Encoding(false));
            // Installer skips .pdb and user data files from payload
            File.WriteAllText(Path.Combine(payloadDir, "RollCallApp.WinUI3.pdb"), "SHOULD_SKIP", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(payloadDir, InstallConstants.RosterFileName), "默认甲\n默认乙\n", new UTF8Encoding(false));
            return payloadDir;
        }

        [Fact]
        public async Task InstallTransaction_FreshUpgradeRollbackAndManifestUninstall_WorkEndToEnd()
        {
            string payloadDir = CreateSamplePayload();
            string targetDir = Path.Combine(_tempRoot, "installed-app");
            var service = new InstallerTransactionService(NoOpInstallerSystemIntegration.Instance, "3.6.1");

            // 1. Fresh install with custom roster
            byte[] roster1 = new UTF8Encoding(false).GetBytes("张三\n李四\n");
            InstallResult fresh = await service.InstallAsync(
                new InstallOptions(payloadDir, targetDir, false, false, roster1, SkipSystemIntegration: true),
                progress: null,
                CancellationToken.None);

            Assert.True(fresh.Success, fresh.ErrorMessage);
            Assert.False(fresh.BackedUpOldRoster);
            Assert.True(File.Exists(Path.Combine(targetDir, InstallConstants.AppExeName)));
            Assert.True(File.Exists(Path.Combine(targetDir, "Assets", "app_icon.ico")));
            Assert.True(File.Exists(Path.Combine(targetDir, InstallConstants.InstallManifestFileName)));
            Assert.False(File.Exists(Path.Combine(targetDir, "RollCallApp.WinUI3.pdb")));
            Assert.Equal("张三\n李四\n", File.ReadAllText(Path.Combine(targetDir, InstallConstants.RosterFileName), Encoding.UTF8));

            // Create unrelated user data that upgrade/uninstall must never erase
            string userNotesPath = Path.Combine(targetDir, "teacher-notes.txt");
            File.WriteAllText(userNotesPath, "keep-me", new UTF8Encoding(false));

            // 2. Upgrade with new roster -> backs up old roster into .bak
            byte[] roster2 = new UTF8Encoding(false).GetBytes("王五\n赵六\n");
            InstallResult upgrade = await service.InstallAsync(
                new InstallOptions(payloadDir, targetDir, false, false, roster2, SkipSystemIntegration: true),
                progress: null,
                CancellationToken.None);

            Assert.True(upgrade.Success, upgrade.ErrorMessage);
            Assert.True(upgrade.BackedUpOldRoster);
            Assert.Equal("王五\n赵六\n", File.ReadAllText(Path.Combine(targetDir, InstallConstants.RosterFileName), Encoding.UTF8));
            Assert.Equal("张三\n李四\n", File.ReadAllText(Path.Combine(targetDir, InstallConstants.RosterBackupFileName), Encoding.UTF8));

            // 3. Failed upgrade mid-flight rolls back overwritten payload to V1 content
            string payloadV2 = Path.Combine(_tempRoot, "payload-v2");
            Directory.CreateDirectory(payloadV2);
            File.WriteAllText(Path.Combine(payloadV2, InstallConstants.AppExeName), "FAKE_EXE_V2", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(payloadV2, "RollCallCore.dll"), "FAKE_CORE_V2", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(payloadV2, "ExtraNewFile.dll"), "NEW_SHOULD_ROLLBACK", new UTF8Encoding(false));

            using (var cts = new CancellationTokenSource())
            {
                int reports = 0;
                var cancellingProgress = new Progress<double>(_ =>
                {
                    if (Interlocked.Increment(ref reports) >= 2)
                    {
                        cts.Cancel();
                    }
                });

                // Call synchronously via InstallCore or Progress with synchronous invocation:
                InstallResult failed = service.InstallCore(
                    new InstallOptions(payloadV2, targetDir, false, false, null, SkipSystemIntegration: true),
                    new SynchronousProgress<double>(_ =>
                    {
                        if (Interlocked.Increment(ref reports) >= 2)
                        {
                            cts.Cancel();
                        }
                    }),
                    cts.Token);

                Assert.False(failed.Success);
                Assert.Equal("FAKE_EXE_V1", File.ReadAllText(Path.Combine(targetDir, InstallConstants.AppExeName), Encoding.UTF8));
                Assert.Equal("FAKE_CORE_V1", File.ReadAllText(Path.Combine(targetDir, "RollCallCore.dll"), Encoding.UTF8));
                Assert.False(File.Exists(Path.Combine(targetDir, "ExtraNewFile.dll")));
            }

            // 4. Uninstall with keepRoster: true removes app binaries & manifest but keeps roster + user notes
            (bool okKeep, string? errKeep) = await service.UninstallAsync(
                targetDir,
                keepRoster: true,
                skipSystemIntegration: true,
                scheduleSelfCleanup: false);

            Assert.True(okKeep, errKeep);
            Assert.False(File.Exists(Path.Combine(targetDir, InstallConstants.AppExeName)));
            Assert.False(File.Exists(Path.Combine(targetDir, InstallConstants.InstallManifestFileName)));
            Assert.True(File.Exists(Path.Combine(targetDir, InstallConstants.RosterFileName)));
            Assert.True(File.Exists(userNotesPath));

            // 5. Re-install then uninstall with keepRoster: false removes roster/settings too, still keeping teacher-notes.txt
            InstallResult reinstall = await service.InstallAsync(
                new InstallOptions(payloadDir, targetDir, false, false, null, SkipSystemIntegration: true),
                progress: null,
                CancellationToken.None);
            Assert.True(reinstall.Success, reinstall.ErrorMessage);

            (bool okWipe, string? errWipe) = await service.UninstallAsync(
                targetDir,
                keepRoster: false,
                skipSystemIntegration: true,
                scheduleSelfCleanup: false);

            Assert.True(okWipe, errWipe);
            Assert.False(File.Exists(Path.Combine(targetDir, InstallConstants.AppExeName)));
            Assert.False(File.Exists(Path.Combine(targetDir, InstallConstants.RosterFileName)));
            Assert.False(File.Exists(Path.Combine(targetDir, InstallConstants.SettingsFileName)));
            Assert.True(File.Exists(userNotesPath));
        }

        [Fact]
        public async Task InstallPathGuard_And_Uninstall_RefuseForeignAndUnsafeDirectories()
        {
            string foreignDir = Path.Combine(_tempRoot, "foreign-dir");
            Directory.CreateDirectory(foreignDir);
            string foreignFile = Path.Combine(foreignDir, "important.docx");
            File.WriteAllText(foreignFile, "user data");
            File.WriteAllText(Path.Combine(foreignDir, InstallConstants.AppExeName), "fake exe");

            var service = new InstallerTransactionService(NoOpInstallerSystemIntegration.Instance, "3.6.1");
            (bool okForeign, string? errForeign) = await service.UninstallAsync(
                foreignDir,
                keepRoster: false,
                skipSystemIntegration: true,
                scheduleSelfCleanup: false);

            Assert.False(okForeign);
            Assert.Contains("安装清单", errForeign);
            Assert.True(File.Exists(foreignFile));

            Assert.False(InstallPathGuard.ValidateInstallDirectory(string.Empty, out _, out _));
            Assert.False(InstallPathGuard.ValidateInstallDirectory("relative/sub", out _, out _));
            Assert.False(InstallPathGuard.ValidateInstallDirectory(@"\\server\share\RollCall", out _, out _));
            Assert.True(InstallPathGuard.IsForbiddenDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            Assert.True(InstallPathGuard.IsForbiddenDirectory(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

            string safePath = Path.Combine(_tempRoot, "CustomSubFolder");
            Assert.True(InstallPathGuard.ValidateInstallDirectory(safePath, out string normSafe, out string? safeErr));
            Assert.Null(safeErr);
            Assert.False(string.IsNullOrWhiteSpace(normSafe));

            // Registry mismatch check when system integration is active
            string installedDir = Path.Combine(_tempRoot, "registered-dir");
            Directory.CreateDirectory(installedDir);
            File.WriteAllText(Path.Combine(installedDir, InstallConstants.AppExeName), "exe");
            File.WriteAllText(Path.Combine(installedDir, InstallConstants.InstallManifestFileName), InstallConstants.InstallManifestHeader + "\n");

            Assert.False(InstallPathGuard.ValidateUninstallDirectory(
                installedDir,
                skipSystemIntegration: false,
                readRegisteredInstallLocation: () => Path.Combine(_tempRoot, "other-dir"),
                out _,
                out string? mismatchErr));
            Assert.Contains("注册位置不一致", mismatchErr);
        }

        [Fact]
        public async Task RosterSourceLoader_ValidatesHttpsRedirectsContentTypeSizeMarkupAndLocalFiles()
        {
            Assert.True(RosterSourceLoader.IsAllowedRosterUri(new Uri("https://example.com/list.txt")));
            Assert.True(RosterSourceLoader.IsAllowedRosterUri(new Uri("http://127.0.0.1:8080/list.txt")));
            Assert.False(RosterSourceLoader.IsAllowedRosterUri(new Uri("http://example.com/list.txt")));

            // Plain HTTP non-loopback URL rejected before network request
            using (var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))))
            {
                RosterPreviewResult httpRes = await RosterSourceLoader.FetchFromUrlAsync("http://example.com/roster.txt", client, CancellationToken.None);
                Assert.False(httpRes.Success);
                Assert.Contains("HTTPS", httpRes.StatusText);
            }

            // HTTPS redirect downgrading to non-HTTPS blocked
            using (var client = new HttpClient(new StubHandler(_ =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.Redirect);
                r.Headers.Location = new Uri("http://evil.example.com/roster.txt");
                return r;
            })))
            {
                RosterPreviewResult downgrade = await RosterSourceLoader.FetchFromUrlAsync("https://example.com/r.txt", client, CancellationToken.None);
                Assert.False(downgrade.Success);
                Assert.Contains("非 HTTPS", downgrade.StatusText);
            }

            // Excess redirects rejected (> 5 hops)
            using (var client = new HttpClient(new StubHandler(req =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.Redirect);
                r.Headers.Location = new Uri("https://example.com/hop");
                return r;
            })))
            {
                RosterPreviewResult tooMany = await RosterSourceLoader.FetchFromUrlAsync("https://example.com/start", client, CancellationToken.None);
                Assert.False(tooMany.Success);
                Assert.Contains("重定向次数过多", tooMany.StatusText);
            }

            // HTML document disguised as text/plain rejected
            using (var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<!DOCTYPE html><html><body>Login</body></html>", Encoding.UTF8, "text/plain")
            })))
            {
                RosterPreviewResult htmlRes = await RosterSourceLoader.FetchFromUrlAsync("https://example.com/page", client, CancellationToken.None);
                Assert.False(htmlRes.Success);
                Assert.Contains("网页", htmlRes.StatusText);
            }

            // Unsupported MIME type rejected
            using (var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"names\":[\"A\"]}", Encoding.UTF8, "application/json")
            })))
            {
                RosterPreviewResult jsonRes = await RosterSourceLoader.FetchFromUrlAsync("https://example.com/data.json", client, CancellationToken.None);
                Assert.False(jsonRes.Success);
                Assert.Contains("不支持的内容类型", jsonRes.StatusText);
            }

            // Over 2 MB rejected
            using (var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[RosterSourceLoader.MaxRosterBytes + 10])
            })))
            {
                RosterPreviewResult bigRes = await RosterSourceLoader.FetchFromUrlAsync("https://example.com/huge.txt", client, CancellationToken.None);
                Assert.False(bigRes.Success);
                Assert.Contains("2 MB", bigRes.StatusText);
            }

            // Valid UTF-8 roster over HTTPS succeeds
            using (var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("张三\n李四\n#王五\n", Encoding.UTF8, "text/plain")
            })))
            {
                RosterPreviewResult okRes = await RosterSourceLoader.FetchFromUrlAsync("https://example.com/roster.txt", client, CancellationToken.None);
                Assert.True(okRes.Success);
                Assert.Equal(3, okRes.Entries.Length);
                Assert.Contains("可抽 2", okRes.StatusText);
            }

            // Local TXT loading
            RosterPreviewResult missing = RosterSourceLoader.LoadFromLocalFile(Path.Combine(_tempRoot, "missing.txt"));
            Assert.False(missing.Success);

            string localFile = Path.Combine(_tempRoot, "local-roster.txt");
            File.WriteAllText(localFile, "陈一\n陈二\n", new UTF8Encoding(false));
            RosterPreviewResult localOk = RosterSourceLoader.LoadFromLocalFile(localFile);
            Assert.True(localOk.Success);
            Assert.Equal(2, localOk.Entries.Length);
        }

        private sealed class SynchronousProgress<T> : IProgress<T>
        {
            private readonly Action<T> _handler;

            public SynchronousProgress(Action<T> handler)
            {
                _handler = handler;
            }

            public void Report(T value) => _handler(value);
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(_responder(request));
            }
        }
    }
}
