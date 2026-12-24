// =============================================================
// Windows Setup Assistant v2 — Configuration Validator
// Author: Sebastian Santos
// =============================================================
using System;
using System.Collections.Generic;
using System.Linq;
using WindowsSetupAssistant.Models;

namespace WindowsSetupAssistant.Services
{
    public static class ConfigValidator
    {
        private static readonly HashSet<string> SupportedMethods =
            new(StringComparer.OrdinalIgnoreCase) { "winget", "blob", "local", "download", "workspace" };

        public static IReadOnlyList<string> Validate(AppConfig config)
        {
            var errors = new List<string>();
            if (!string.IsNullOrWhiteSpace(config.Theme) && !ThemeService.IsValidTheme(config.Theme))
                errors.Add($"theme '{config.Theme}' is not recognized (valid: {string.Join(", ", ThemeService.ThemeOrder)})");

            if (config.Applications == null || config.Applications.Count == 0)
            {
                errors.Add("applications must contain at least one app");
                return errors;
            }

            var duplicateNames = config.Applications
                .Where(app => !string.IsNullOrWhiteSpace(app.Name))
                .GroupBy(app => app.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key);
            foreach (string name in duplicateNames)
                errors.Add($"duplicate application name: {name}");

            for (int index = 0; index < config.Applications.Count; index++)
            {
                AppEntry app = config.Applications[index];
                string label = string.IsNullOrWhiteSpace(app.Name) ? $"application #{index + 1}" : app.Name;
                string method = app.InstallMethod?.Trim() ?? "";

                if (string.IsNullOrWhiteSpace(app.Name))
                    errors.Add($"application #{index + 1}: name is required");
                if (!SupportedMethods.Contains(method))
                    errors.Add($"{label}: installMethod must be winget, blob, local, download, or workspace");
                if (app.TimeoutMinutes <= 0)
                    errors.Add($"{label}: timeoutMinutes must be greater than zero");
                if (app.SupportedArchitectures == null || app.SupportedArchitectures.Count == 0)
                    errors.Add($"{label}: supportedArchitectures must include x64, arm64, or both");
                else
                {
                    foreach (string architecture in app.SupportedArchitectures)
                    {
                        if (!architecture.Equals("x64", StringComparison.OrdinalIgnoreCase)
                            && !architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase))
                            errors.Add($"{label}: unsupported architecture '{architecture}'");
                    }
                }

                if (method.Equals("winget", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(app.WingetId))
                    errors.Add($"{label}: wingetId is required for installMethod winget");
                else if (method.Equals("local", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(app.InstallerPath))
                    errors.Add($"{label}: installerPath is required for installMethod local");
                else if (method.Equals("download", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(app.DownloadUrl))
                    errors.Add($"{label}: downloadUrl is required for installMethod download");
                else if (method.Equals("blob", StringComparison.OrdinalIgnoreCase))
                {
                    bool hasFolder = !string.IsNullOrWhiteSpace(app.BlobFolder)
                        || !string.IsNullOrWhiteSpace(app.BlobFolderArm64);
                    bool hasLocation = !string.IsNullOrWhiteSpace(app.BlobUrl)
                        || hasFolder
                        || !string.IsNullOrWhiteSpace(app.BlobPath)
                        || !string.IsNullOrWhiteSpace(app.BlobPathArm64);
                    if (!hasLocation)
                        errors.Add($"{label}: blobUrl, blobFolder, or blobPath is required for installMethod blob");
                    if (app.VersionDiscovery && !hasFolder)
                        errors.Add($"{label}: blobFolder or blobFolderArm64 is required when versionDiscovery is true");
                    if (string.IsNullOrWhiteSpace(config.BlobContainerUrl)
                        && string.IsNullOrWhiteSpace(app.BlobUrl))
                        errors.Add($"{label}: config.yaml blobContainerUrl is required for this Blob app");
                }
            }

            return errors;
        }
    }
}
