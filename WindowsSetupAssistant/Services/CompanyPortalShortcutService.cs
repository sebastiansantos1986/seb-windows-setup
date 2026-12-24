// =============================================================
// CompanyPortalShortcutService.cs
// Author: Sebastian Santos
//
// Creates a desktop shortcut for the Microsoft Company Portal Store
// app. Generates a real .ico file from the AppX package assets so the
// shortcut renders with the proper icon (PNG icons in shortcuts are
// flaky and often show generic).
//
// Direct filesystem enumeration of C:\Program Files\WindowsApps - no
// PowerShell SDK or AppX management API dependency to keep the build
// small. Requires elevation, which the OOBE app already has.
//
// Place this file in WindowsSetupAssistant\Services\
// =============================================================
using System;
using System.IO;
using System.Linq;
using System.Xml;

namespace WindowsSetupAssistant.Services
{
    public class CompanyPortalShortcutService
    {
        public event Action<string>? LogMessage;
        private void Log(string msg) => LogMessage?.Invoke(msg);

        // All Users locations - every user on the device sees the shortcut
        private const string IconDirAllUsers     = @"C:\ProgramData\Forcepoint";
        private const string IconFileName        = "CompanyPortal.ico";
        private const string ShortcutDirAllUsers = @"C:\Users\Public\Desktop";
        private const string ShortcutFileName    = "Company Portal.lnk";

        // Company Portal AUMID is well-known and stable across versions
        private const string CompanyPortalAumid =
            @"shell:AppsFolder\Microsoft.CompanyPortal_8wekyb3d8bbwe!App";

        /// <summary>
        /// Main entry point. Returns true if shortcut was created.
        /// Never throws - shortcut creation is best-effort and shouldn't
        /// fail the deployment.
        /// </summary>
        public bool TryCreateDesktopShortcut()
        {
            try
            {
                Log("Locating Company Portal package...");
                string? installLocation = FindCompanyPortalInstallDir();
                if (installLocation == null)
                {
                    Log("Skipped: Company Portal package not found in WindowsApps.");
                    return false;
                }
                Log($"Found: {installLocation}");

                string? pngPath = FindBestIconPng(installLocation);
                if (pngPath == null)
                {
                    Log("Could not find a suitable icon PNG. Skipping shortcut.");
                    return false;
                }
                Log($"Source PNG: {Path.GetFileName(pngPath)}");

                Directory.CreateDirectory(IconDirAllUsers);
                string icoPath = Path.Combine(IconDirAllUsers, IconFileName);
                if (!ConvertPngToIco(pngPath, icoPath))
                {
                    Log("PNG->ICO conversion failed. Skipping shortcut.");
                    return false;
                }
                Log($"ICO written: {icoPath}");

                Directory.CreateDirectory(ShortcutDirAllUsers);
                string lnkPath = Path.Combine(ShortcutDirAllUsers, ShortcutFileName);
                CreateShortcut(lnkPath, icoPath);
                Log($"Shortcut created: {lnkPath}");

                return true;
            }
            catch (Exception ex)
            {
                Log($"Skipped due to error: {ex.Message}");
                return false;
            }
        }

        // ----------------------------------------------------------------
        // Step 1: locate the Company Portal install directory
        // ----------------------------------------------------------------
        private string? FindCompanyPortalInstallDir()
        {
            const string root = @"C:\Program Files\WindowsApps";
            if (!Directory.Exists(root))
            {
                Log("WindowsApps folder doesn't exist.");
                return null;
            }

            try
            {
                // Match folders named:
                //   Microsoft.CompanyPortal_<version>_<arch>__<publisherKey>
                // Pick the highest version (sort by name desc - works because
                // version is part of the folder name).
                var matches = Directory
                    .EnumerateDirectories(root, "Microsoft.CompanyPortal_*", SearchOption.TopDirectoryOnly)
                    .Where(d =>
                    {
                        // Filter out resource packages - we want the main one
                        // with AppxManifest.xml
                        try { return File.Exists(Path.Combine(d, "AppxManifest.xml")); }
                        catch { return false; }
                    })
                    .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return matches.FirstOrDefault();
            }
            catch (UnauthorizedAccessException)
            {
                Log("Access denied to WindowsApps - need elevation.");
                return null;
            }
            catch (Exception ex)
            {
                Log($"Error enumerating WindowsApps: {ex.Message}");
                return null;
            }
        }

        // ----------------------------------------------------------------
        // Step 2: read manifest, pick the best icon PNG
        // ----------------------------------------------------------------
        private string? FindBestIconPng(string packageDir)
        {
            try
            {
                string manifestPath = Path.Combine(packageDir, "AppxManifest.xml");
                if (!File.Exists(manifestPath))
                {
                    Log("AppxManifest.xml not found.");
                    return null;
                }

                var xml = new XmlDocument();
                xml.Load(manifestPath);

                // Find <uap:VisualElements Square44x44Logo="...">. Namespace
                // handling can be inconsistent so we search by local name
                // across all elements.
                string? logoRel = null;
                var allNodes = xml.GetElementsByTagName("*");
                foreach (XmlNode n in allNodes)
                {
                    if (n.LocalName != "VisualElements") continue;
                    string? attr = n.Attributes?["Square44x44Logo"]?.Value;
                    if (!string.IsNullOrEmpty(attr)) { logoRel = attr; break; }
                }

                if (string.IsNullOrEmpty(logoRel))
                {
                    Log("Square44x44Logo not found in manifest.");
                    return null;
                }

                // logoRel looks like: Assets\CompanyPortalAppList.png
                string logoBase = Path.GetFileNameWithoutExtension(logoRel);
                string logoDir = Path.Combine(packageDir, Path.GetDirectoryName(logoRel) ?? "");

                if (!Directory.Exists(logoDir))
                {
                    Log($"Asset folder not found: {logoDir}");
                    return null;
                }

                // Prefer the targetsize-256 colored variant. Skip
                // contrast/unplated/altform variants - they're monochrome
                // or transparent and look weird as desktop icons.
                var candidates = Directory
                    .GetFiles(logoDir, $"{logoBase}.targetsize-256*.png")
                    .Where(f =>
                    {
                        string n = Path.GetFileName(f).ToLowerInvariant();
                        return !n.Contains("contrast") &&
                               !n.Contains("unplated") &&
                               !n.Contains("altform");
                    })
                    .ToList();

                if (candidates.Count > 0) return candidates.First();

                // Fallback: any targetsize-256 file
                var fallback = Directory.GetFiles(logoDir, $"{logoBase}.targetsize-256*.png");
                if (fallback.Length > 0) return fallback.First();

                // Last resort: any PNG with the logo base name
                var anyMatch = Directory.GetFiles(logoDir, $"{logoBase}*.png");
                return anyMatch.Length > 0 ? anyMatch.First() : null;
            }
            catch (Exception ex)
            {
                Log($"Error reading manifest: {ex.Message}");
                return null;
            }
        }

        // ----------------------------------------------------------------
        // Step 3: PNG -> single-entry PNG-embedded ICO
        //
        // Format: ICONDIR (6 bytes) + ICONDIRENTRY (16 bytes) + raw PNG.
        // Windows Vista+ supports PNG-embedded ICOs natively.
        // ----------------------------------------------------------------
        private bool ConvertPngToIco(string pngPath, string icoPath)
        {
            try
            {
                byte[] pngBytes = File.ReadAllBytes(pngPath);

                if (pngBytes.Length < 24)
                {
                    Log("PNG file too small.");
                    return false;
                }

                // Read PNG width/height from IHDR chunk:
                //   8 bytes magic + 4 bytes IHDR length + 4 bytes "IHDR" +
                //   4 bytes width + 4 bytes height (big-endian)
                int width  = (pngBytes[16] << 24) | (pngBytes[17] << 16) | (pngBytes[18] << 8) | pngBytes[19];
                int height = (pngBytes[20] << 24) | (pngBytes[21] << 16) | (pngBytes[22] << 8) | pngBytes[23];

                // ICO header uses one byte for size; 0 means "256 or larger"
                byte wByte = width  >= 256 ? (byte)0 : (byte)width;
                byte hByte = height >= 256 ? (byte)0 : (byte)height;

                using var fs = File.Create(icoPath);
                using var bw = new BinaryWriter(fs);

                // ICONDIR header (6 bytes)
                bw.Write((ushort)0);   // Reserved (must be 0)
                bw.Write((ushort)1);   // Type: 1 = ICO
                bw.Write((ushort)1);   // Image count

                // ICONDIRENTRY (16 bytes)
                bw.Write(wByte);                           // Width
                bw.Write(hByte);                           // Height
                bw.Write((byte)0);                         // Color count
                bw.Write((byte)0);                         // Reserved
                bw.Write((ushort)1);                       // Color planes
                bw.Write((ushort)32);                      // Bits per pixel
                bw.Write((uint)pngBytes.Length);           // Image size
                bw.Write((uint)22);                        // Image offset (6+16)

                // Image data: raw PNG bytes embedded
                bw.Write(pngBytes);

                bw.Flush();
                return true;
            }
            catch (Exception ex)
            {
                Log($"PNG->ICO conversion failed: {ex.Message}");
                return false;
            }
        }

        // ----------------------------------------------------------------
        // Step 4: Create the .lnk via WScript.Shell COM
        // ----------------------------------------------------------------
        private void CreateShortcut(string lnkPath, string iconPath)
        {
            // Overwrite cleanly
            try { if (File.Exists(lnkPath)) File.Delete(lnkPath); } catch { }

            Type? wshType = Type.GetTypeFromProgID("WScript.Shell");
            if (wshType == null)
                throw new InvalidOperationException("WScript.Shell COM not available.");

            dynamic? wsh = Activator.CreateInstance(wshType);
            if (wsh == null)
                throw new InvalidOperationException("Could not create WScript.Shell instance.");

            try
            {
                dynamic shortcut = wsh.CreateShortcut(lnkPath);
                shortcut.TargetPath   = "explorer.exe";
                shortcut.Arguments    = CompanyPortalAumid;
                shortcut.IconLocation = $"{iconPath},0";
                shortcut.Description  = "Self-service apps and device management";
                shortcut.Save();
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(wsh);
            }
        }
    }
}
