// =============================================================
// Windows Setup Assistant
// Author: Sebastian Santos
// =============================================================
using System;
using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WindowsSetupAssistant.Views
{
    public partial class CompletionWindow : Window
    {
        private readonly bool _dryRun;
        private readonly bool _rebootRequired;

        public CompletionWindow(bool dryRun, bool rebootRequired = false)
        {
            InitializeComponent();
            _dryRun = dryRun;
            _rebootRequired = rebootRequired;

            // Load banner image
            try
            {
                string bannerPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "banner.jpg");
                if (System.IO.File.Exists(bannerPath))
                {
                    var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(bannerPath, UriKind.Absolute);
                    bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    BannerImage.Source = bitmap;
                }
            }
            catch { }

            Loaded += (s, e) =>
            {
                LoadSystemInfo();
                if (_rebootRequired)
                    ShowRebootBanner();
            };
        }

        private void LoadSystemInfo()
        {
            try
            {
                // Computer Info (left card)
                AddRow(ComputerInfoPanel, "Computer Name", Environment.MachineName);
                AddRow(ComputerInfoPanel, "Manufacturer", GetWmiValue("Win32_ComputerSystem", "Manufacturer"));
                AddRow(ComputerInfoPanel, "Model", GetWmiValue("Win32_ComputerSystem", "Model"));
                AddRow(ComputerInfoPanel, "Serial Number", GetWmiValue("Win32_BIOS", "SerialNumber"));
                AddRow(ComputerInfoPanel, "Processor", GetWmiValue("Win32_Processor", "Name"));
                AddRow(ComputerInfoPanel, "Total RAM", GetTotalRam());
                AddRow(ComputerInfoPanel, "Operating System", GetWmiValue("Win32_OperatingSystem", "Caption").Trim());
                AddRow(ComputerInfoPanel, "OS Build", GetWmiValue("Win32_OperatingSystem", "BuildNumber"));

                string bitlocker = GetBitLockerStatus();
                bool encrypted = bitlocker.Contains("Fully Encrypted") || bitlocker.Contains("Protection On");
                AddRow(ComputerInfoPanel, "Disk Encryption", bitlocker,
                    encrypted ? Color.FromRgb(0, 220, 130) : Color.FromRgb(255, 200, 50));

                // User Info (right card)
                string rawUsername = Environment.UserName;
                string fullName = GetFullName(rawUsername);
                string formattedUsername;
                string displayName;

                if (rawUsername.Contains('.'))
                {
                    // Username is already first.last — use as-is
                    formattedUsername = rawUsername.ToLower();
                    var dotParts = rawUsername.Split('.');
                    displayName = $"{Capitalize(dotParts[^1])}, {Capitalize(dotParts[0])}";
                }
                else if (rawUsername.Contains(' '))
                {
                    // Username has spaces (e.g., "Sebastian Santos") — convert to first.last
                    var spaceParts = rawUsername.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    formattedUsername = string.Join(".", spaceParts).ToLower();
                    displayName = $"{Capitalize(spaceParts[^1])}, {Capitalize(spaceParts[0])}";
                }
                else if (!string.IsNullOrWhiteSpace(fullName) && fullName.Contains(' '))
                {
                    // Raw username is single word but WMI has full name — derive from that
                    var nameParts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    formattedUsername = string.Join(".", nameParts).ToLower();
                    displayName = $"{Capitalize(nameParts[^1])}, {Capitalize(nameParts[0])}";
                }
                else
                {
                    // Fallback: single name, no way to split
                    formattedUsername = rawUsername.ToLower();
                    displayName = Capitalize(rawUsername);
                }

                AddRow(UserInfoPanel, "Username", formattedUsername);
                AddRow(UserInfoPanel, "Display Name", displayName);

                // ================================================================
                // EMAIL DOMAIN CONFIGURATION
                // Change the domain below to match your organization's email domain.
                // Example: "contoso.com", "mycompany.org", etc.
                // ================================================================
                const string emailDomain = "forcepoint.com";
                string emailAddress = $"{formattedUsername}@{emailDomain}";
                AddRow(UserInfoPanel, "Email Address", emailAddress);
            }
            catch (Exception ex)
            {
                AddRow(ComputerInfoPanel, "Error", $"Could not retrieve info: {ex.Message}");
            }
        }

        private void AddRow(StackPanel panel, string label, string value, Color? valueColor = null)
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var labelBlock = new TextBlock
            {
                Text = label, FontSize = 11,
                Foreground = (SolidColorBrush)FindResource("TextMutedBrush"),
                Margin = new Thickness(0, 0, 0, 1)
            };
            Grid.SetRow(labelBlock, 0);

            var valueBlock = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(value) ? "N/A" : value,
                FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = valueColor.HasValue
                    ? new SolidColorBrush(valueColor.Value)
                    : (SolidColorBrush)FindResource("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(valueBlock, 1);

            grid.Children.Add(labelBlock);
            grid.Children.Add(valueBlock);

            // Add subtle separator
            var sep = new Border
            {
                Height = 1, Margin = new Thickness(0, 6, 0, 2),
                Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255))
            };

            panel.Children.Add(grid);
            panel.Children.Add(sep);
        }

        private string GetWmiValue(string wmiClass, string property)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
                foreach (ManagementObject obj in searcher.Get())
                {
                    var val = obj[property]?.ToString();
                    if (!string.IsNullOrWhiteSpace(val)) return val;
                }
            }
            catch { }
            return "N/A";
        }

        private string GetTotalRam()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (ulong.TryParse(obj["TotalPhysicalMemory"]?.ToString(), out ulong bytes))
                        return $"{bytes / (1024.0 * 1024 * 1024):F1} GB";
                }
            }
            catch { }
            return "N/A";
        }

        private string GetIpAddress()
        {
            try
            {
                foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (iface.OperationalStatus == OperationalStatus.Up &&
                        iface.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    {
                        foreach (var addr in iface.GetIPProperties().UnicastAddresses)
                        {
                            if (addr.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                                return addr.Address.ToString();
                        }
                    }
                }
            }
            catch { }
            return "N/A";
        }

        private string GetFullName(string username)
        {
            // Try WMI lookup for full name
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    $"SELECT FullName FROM Win32_UserAccount WHERE Name = '{username}'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    var fullName = obj["FullName"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(fullName))
                        return fullName.Trim();
                }
            }
            catch { }
            return "";
        }

        /// <summary>
        /// Capitalizes the first letter of a string (e.g., "santos" -> "Santos")
        /// </summary>
        private static string Capitalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return char.ToUpper(s[0]) + s[1..].ToLower();
        }

        private string GetBitLockerStatus()
        {
            if (_dryRun) return "Fully Encrypted (simulated)";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "manage-bde", Arguments = "-status C:",
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
                };
                using var process = Process.Start(psi);
                if (process != null)
                {
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    if (output.Contains("Fully Encrypted") || output.Contains("100%")) return "Fully Encrypted";
                    if (output.Contains("Fully Decrypted")) return "Not Encrypted";
                    if (output.Contains("Encryption in Progress")) return "Encryption In Progress";
                    if (output.Contains("Protection On")) return "Protection On";
                    if (output.Contains("Protection Off")) return "Protection Off (Suspended)";
                }
            }
            catch { }
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftVolumeEncryption",
                    "SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = 'C:'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    return obj["ProtectionStatus"]?.ToString() switch
                    {
                        "0" => "Not Encrypted", "1" => "Fully Encrypted",
                        "2" => "Encryption In Progress", var s => $"Status: {s}"
                    };
                }
            }
            catch { }
            return "Unable to determine";
        }

        private void ShowRebootBanner()
        {
            // Build the reboot banner dynamically and insert before the Close button
            var banner = new Border
            {
                CornerRadius = new System.Windows.CornerRadius(8),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 16),
                Background = new SolidColorBrush(Color.FromRgb(30, 15, 5)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(255, 160, 30)),
                BorderThickness = new Thickness(1)
            };

            var bannerGrid = new Grid();
            bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Warning icon
            var icon = new TextBlock
            {
                Text = "⚠",
                FontSize = 22,
                Foreground = new SolidColorBrush(Color.FromRgb(255, 160, 30)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(icon, 0);

            // Message
            var msgPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var msgTitle = new TextBlock
            {
                Text = "Restart Required",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(255, 160, 30))
            };
            var msgSub = new TextBlock
            {
                Text = "One or more apps require a restart to complete installation.",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(200, 180, 140)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            msgPanel.Children.Add(msgTitle);
            msgPanel.Children.Add(msgSub);
            Grid.SetColumn(msgPanel, 1);

            // Restart Now button
            var restartBtn = new Button
            {
                Content = "Restart Now",
                Width = 120,
                Height = 36,
                Margin = new Thickness(12, 0, 8, 0),
                Background = new SolidColorBrush(Color.FromRgb(255, 160, 30)),
                Foreground = new SolidColorBrush(Color.FromRgb(20, 10, 0)),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            restartBtn.Template = CreateRoundedButtonTemplate(Color.FromRgb(255, 160, 30));
            restartBtn.Click += (s, e) => RestartNow();
            Grid.SetColumn(restartBtn, 2);

            // Restart Later button
            var laterBtn = new Button
            {
                Content = "Later",
                Width = 80,
                Height = 36,
                Margin = new Thickness(0, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(40, 30, 15)),
                Foreground = new SolidColorBrush(Color.FromRgb(200, 180, 140)),
                FontSize = 13,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromRgb(100, 80, 30)),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            laterBtn.Template = CreateRoundedButtonTemplate(Color.FromRgb(40, 30, 15));
            laterBtn.Click += (s, e) => Close();
            Grid.SetColumn(laterBtn, 3);

            bannerGrid.Children.Add(icon);
            bannerGrid.Children.Add(msgPanel);
            bannerGrid.Children.Add(restartBtn);
            bannerGrid.Children.Add(laterBtn);
            banner.Child = bannerGrid;

            // Insert banner before the Close button (last row in the content grid)
            // Find the root content grid and insert
            RebootBannerPlaceholder.Visibility = Visibility.Collapsed;
            RebootBannerContainer.Children.Add(banner);
            RebootBannerContainer.Visibility = Visibility.Visible;
        }

        private ControlTemplate CreateRoundedButtonTemplate(Color bgColor)
        {
            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            contentFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            contentFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(contentFactory);
            template.VisualTree = borderFactory;
            return template;
        }

        private void RestartNow()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "shutdown",
                    Arguments = "/r /t 10 /c \"Setup complete. Restarting in 10 seconds.\"",

                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not initiate restart: {ex.Message}\n\nPlease restart manually.",
                    "Restart Required", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
