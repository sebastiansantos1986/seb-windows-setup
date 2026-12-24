// =============================================================
// Windows Setup Assistant v2 — Support Bundle Export Service
// Author: Sebastian Santos
//
// Packages OOBE logs + a sanitized device & deployment summary JSON
// into a single .zip file for helpdesk diagnostics.
// =============================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using WindowsSetupAssistant.Models;

namespace WindowsSetupAssistant.Services
{
    public static class SupportBundleService
    {
        public static string ExportBundle(
            string architecture,
            IReadOnlyList<DeploymentItem> items,
            string totalTime)
        {
            string baseDir = @"C:\ProgramData\Forcepoint\OOBE";
            string outputDir = Directory.Exists(baseDir)
                ? baseDir
                : Path.Combine(Path.GetTempPath(), "ForcepointOOBE-Support");
            Directory.CreateDirectory(outputDir);

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string zipPath = Path.Combine(outputDir, $"SupportBundle-{Environment.MachineName}-{stamp}.zip");
            string stagingDir = Path.Combine(Path.GetTempPath(), $"fp-bundle-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);

            try
            {
                var user = InteractiveUserService.ResolveInteractiveUser();
                var summary = new
                {
                    generatedAtUtc = DateTime.UtcNow.ToString("o"),
                    machineName = Environment.MachineName,
                    architecture,
                    interactiveUser = user.Username,
                    totalTime,
                    items = items.Select(i => new
                    {
                        name = i.Name,
                        version = i.Version,
                        method = i.InstallMethod,
                        status = i.Status.ToString(),
                        detail = i.DetailText
                    }).ToList()
                };

                string summaryPath = Path.Combine(stagingDir, "deployment-summary.json");
                File.WriteAllText(summaryPath, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));

                // Copy OOBE logs
                string logsDir = @"C:\ProgramData\Forcepoint\OOBE\logs";
                if (Directory.Exists(logsDir))
                {
                    string destLogs = Path.Combine(stagingDir, "logs");
                    Directory.CreateDirectory(destLogs);
                    foreach (string file in Directory.GetFiles(logsDir, "*.log"))
                    {
                        try { File.Copy(file, Path.Combine(destLogs, Path.GetFileName(file)), overwrite: true); }
                        catch { }
                    }
                }

                // Copy bootstrapper log if present
                const string installLog = @"C:\ProgramData\Forcepoint\OOBE-install.log";
                if (File.Exists(installLog))
                {
                    try { File.Copy(installLog, Path.Combine(stagingDir, "OOBE-install.log"), overwrite: true); }
                    catch { }
                }

                if (File.Exists(zipPath)) File.Delete(zipPath);
                ZipFile.CreateFromDirectory(stagingDir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
                return zipPath;
            }
            finally
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }
        }
    }
}
