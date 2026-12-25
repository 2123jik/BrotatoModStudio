# generalize_details_and_browser.ps1
# Removes Steam-centric assumptions from ModDetailsWindow and DownloadModWindow:
# - Contextual ID labels + strips internal UE prefixes (__loose__: / __ue4ss__:)
# - Adds PrimaryFilename (useful for .pak / .tmod / .dll / .zip / SMAPI)
# - Moves Compatibility/Format to a header badge
# - Replaces hardcoded "Steam Workshop" default page title & clarifies browser-download auto-capture

$ErrorActionPreference = 'Stop'
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

$uiDir = Join-Path (Get-Location) 'src\BrotatoModManager.UI'
if (-not (Test-Path $uiDir)) {
    throw "Please run this script from the repository root (src\BrotatoModManager.UI not found)."
}

function Write-Utf8NoBom([string]$p, [string]$t) {
    [System.IO.File]::WriteAllText($p, $t.TrimStart("`r", "`n"), $utf8NoBom)
    Write-Host "[WRITE] $($p.Substring((Get-Location).Path.Length).TrimStart('\'))" -ForegroundColor Cyan
}

function Read-Norm([string]$p) { [System.IO.File]::ReadAllText($p, $utf8NoBom).Replace("`r`n", "`n") }
function Write-Crlf([string]$p, [string]$t) { [System.IO.File]::WriteAllText($p, $t.Replace("`n", "`r`n"), $utf8NoBom) }

$hasDarkHelper = Test-Path (Join-Path $uiDir 'Infrastructure\DarkWindowHelper.cs')
$srcInitBlock = if ($hasDarkHelper) {
    '        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);'
} else {
    @'
        SourceInitialized += (_, _) =>
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            }
            catch { }
        };
'@.TrimEnd("`r", "`n")
}

# 1. Source-agnostic ModDetailsWindow.xaml
Write-Utf8NoBom (Join-Path $uiDir 'Views\ModDetailsWindow.xaml') @'
<Window x:Class="BrotatoModManager.UI.Views.ModDetailsWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Mod Details"
        Width="740" Height="580" MinWidth="560" MinHeight="420"
        WindowStartupLocation="CenterOwner" ShowInTaskbar="False"
        PreviewKeyDown="Window_PreviewKeyDown"
        Foreground="{StaticResource TextPrimaryBrush}" Background="{StaticResource BgDeepBrush}">
    <Grid>
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="*"/>
            <RowDefinition Height="46"/>
        </Grid.RowDefinitions>

        <!-- Hero Header -->
        <Border Grid.Row="0" Background="{StaticResource BgSurfaceBrush}" BorderBrush="{StaticResource BorderSubtleBrush}" BorderThickness="0,0,0,1" Padding="18,16">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto"/>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>

                <Border Grid.Column="0" Width="84" Height="84" CornerRadius="8" Background="{StaticResource BgElevatedBrush}"
                        BorderBrush="{StaticResource BorderSubtleBrush}" BorderThickness="1" ClipToBounds="True" Margin="0,0,16,0" VerticalAlignment="Top">
                    <Grid>
                        <Path x:Name="FallbackIcon" Data="{StaticResource IconPackage}" Fill="{StaticResource TextMutedBrush}"
                              Width="34" Height="34" Stretch="Uniform" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        <Image x:Name="ImgCover" Stretch="UniformToFill"/>
                    </Grid>
                </Border>

                <StackPanel Grid.Column="1" VerticalAlignment="Center">
                    <TextBlock x:Name="TxtTitle" FontSize="17.5" FontWeight="Bold" TextWrapping="Wrap" LineHeight="23" Foreground="{StaticResource TextPrimaryBrush}"/>

                    <WrapPanel Margin="0,6,0,0" VerticalAlignment="Center">
                        <TextBlock x:Name="TxtAuthor" FontSize="12" Foreground="{StaticResource TextSecondaryBrush}" VerticalAlignment="Center" Margin="0,0,10,4"/>

                        <Border x:Name="PillStatus" CornerRadius="3" Padding="7,2" Margin="0,0,6,4" Background="{StaticResource SuccessPillBrush}">
                            <TextBlock x:Name="TxtStatus" FontSize="10.5" FontWeight="SemiBold" Foreground="{StaticResource SuccessBrush}"/>
                        </Border>
                        <Border CornerRadius="3" Padding="7,2" Margin="0,0,6,4" Background="{StaticResource BgElevatedBrush}" BorderBrush="{StaticResource BorderSubtleBrush}" BorderThickness="1">
                            <TextBlock x:Name="TxtVersion" FontSize="10.5" FontFamily="Consolas" Foreground="{StaticResource TextPrimaryBrush}"/>
                        </Border>
                        <Border CornerRadius="3" Padding="7,2" Margin="0,0,6,4" Background="{StaticResource AccentPillBrush}">
                            <TextBlock x:Name="TxtSource" FontSize="10.5" FontWeight="SemiBold" Foreground="{StaticResource AccentBrush}"/>
                        </Border>
                        <Border x:Name="PillCompat" CornerRadius="3" Padding="7,2" Margin="0,0,6,4" Background="{StaticResource BgElevatedBrush}" BorderBrush="{StaticResource BorderSubtleBrush}" BorderThickness="1" Visibility="Collapsed">
                            <TextBlock x:Name="TxtCompatBadge" FontSize="10.5" Foreground="{StaticResource TextSecondaryBrush}"/>
                        </Border>
                        <Border x:Name="PillUpdate" CornerRadius="3" Padding="7,2" Margin="0,0,6,4" Background="{StaticResource WarningPillBrush}" Visibility="Collapsed">
                            <TextBlock x:Name="TxtUpdate" FontSize="10.5" FontWeight="SemiBold" Foreground="{StaticResource WarningTextBrush}"/>
                        </Border>
                    </WrapPanel>

                    <ItemsControl x:Name="TagsList" Margin="0,4,0,0" Visibility="Collapsed">
                        <ItemsControl.ItemsPanel>
                            <ItemsPanelTemplate><WrapPanel/></ItemsPanelTemplate>
                        </ItemsControl.ItemsPanel>
                        <ItemsControl.ItemTemplate>
                            <DataTemplate>
                                <Border Background="{StaticResource BgElevatedBrush}" BorderBrush="{StaticResource BorderSubtleBrush}"
                                        BorderThickness="1" CornerRadius="3" Padding="6,1.5" Margin="0,0,4,4">
                                    <TextBlock Text="{Binding}" FontSize="10.5" Foreground="{StaticResource TextSecondaryBrush}"/>
                                </Border>
                            </DataTemplate>
                        </ItemsControl.ItemTemplate>
                    </ItemsControl>
                </StackPanel>

                <!-- Optional platform stat (only shown when backend supplies subscription count) -->
                <Border x:Name="SubsCard" Grid.Column="2" Background="{StaticResource BgElevatedBrush}" BorderBrush="{StaticResource BorderSubtleBrush}"
                        BorderThickness="1" CornerRadius="6" Padding="12,8" VerticalAlignment="Top" Margin="12,0,0,0" Visibility="Collapsed">
                    <StackPanel HorizontalAlignment="Center">
                        <TextBlock x:Name="TxtSubsCount" FontSize="15" FontWeight="Bold" Foreground="{StaticResource AccentBrush}" HorizontalAlignment="Center"/>
                        <TextBlock x:Name="LblSubs" FontSize="10.5" Foreground="{StaticResource TextMutedBrush}" HorizontalAlignment="Center" Margin="0,1,0,0"/>
                    </StackPanel>
                </Border>
            </Grid>
        </Border>

        <!-- Universal 4-column Metadata Strip -->
        <Border Grid.Row="1" Background="{StaticResource BgDeepBrush}" Padding="16,10,16,0">
            <Border Background="{StaticResource BgElevatedBrush}" BorderBrush="{StaticResource BorderSubtleBrush}" BorderThickness="1" CornerRadius="6" Padding="0,8">
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="1.15*"/>
                        <ColumnDefinition Width="1"/>
                        <ColumnDefinition Width="1.35*"/>
                        <ColumnDefinition Width="1"/>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="1"/>
                        <ColumnDefinition Width="*"/>
                    </Grid.ColumnDefinitions>

                    <StackPanel Grid.Column="0" Margin="12,0">
                        <TextBlock x:Name="LblModId" FontSize="10.5" Foreground="{StaticResource TextMutedBrush}"/>
                        <Button x:Name="BtnCopyIdInline" Style="{StaticResource LinkCopyButton}" FontFamily="Consolas" FontSize="11.5"
                                FontWeight="SemiBold" Margin="0,2,0,0" HorizontalAlignment="Left" Click="CopyId_Click"/>
                    </StackPanel>
                    <Border Grid.Column="1" Background="{StaticResource BorderSubtleBrush}" Margin="0,2"/>

                    <StackPanel Grid.Column="2" Margin="12,0">
                        <TextBlock x:Name="LblEntryFile" FontSize="10.5" Foreground="{StaticResource TextMutedBrush}"/>
                        <TextBlock x:Name="TxtEntryFile" FontSize="11.5" FontFamily="Consolas" FontWeight="SemiBold" Margin="0,2,0,0" TextTrimming="CharacterEllipsis"/>
                    </StackPanel>
                    <Border Grid.Column="3" Background="{StaticResource BorderSubtleBrush}" Margin="0,2"/>

                    <StackPanel Grid.Column="4" Margin="12,0">
                        <TextBlock x:Name="LblSize" FontSize="10.5" Foreground="{StaticResource TextMutedBrush}"/>
                        <TextBlock x:Name="TxtSizeFiles" FontSize="11.5" FontWeight="SemiBold" Margin="0,2,0,0" TextTrimming="CharacterEllipsis"/>
                    </StackPanel>
                    <Border Grid.Column="5" Background="{StaticResource BorderSubtleBrush}" Margin="0,2"/>

                    <StackPanel Grid.Column="6" Margin="12,0">
                        <TextBlock x:Name="LblUpdated" FontSize="10.5" Foreground="{StaticResource TextMutedBrush}"/>
                        <TextBlock x:Name="TxtUpdated" FontSize="11.5" FontWeight="SemiBold" Margin="0,2,0,0" TextTrimming="CharacterEllipsis"/>
                    </StackPanel>
                </Grid>
            </Border>
        </Border>

        <!-- Warnings / Dependencies Strip -->
        <StackPanel x:Name="AlertArea" Grid.Row="2" Margin="16,8,16,0">
            <Border x:Name="BannerMissingDeps" Background="{StaticResource DangerPillBrush}" BorderBrush="{StaticResource DangerBorderBrush}"
                    BorderThickness="1" CornerRadius="5" Padding="10,6" Margin="0,0,0,6" Visibility="Collapsed">
                <TextBlock x:Name="TxtMissingDeps" FontSize="11.5" FontWeight="SemiBold" Foreground="{StaticResource DangerTextBrush}" TextWrapping="Wrap"/>
            </Border>
            <Border x:Name="BannerSyncIssue" Background="{StaticResource WarningPillBrush}" BorderBrush="{StaticResource WarningBrush}"
                    BorderThickness="1" CornerRadius="5" Padding="10,6" Margin="0,0,0,6" Visibility="Collapsed">
                <TextBlock x:Name="TxtSyncIssue" FontSize="11.5" FontWeight="SemiBold" Foreground="{StaticResource WarningTextBrush}" TextWrapping="Wrap"/>
            </Border>
            <Border x:Name="BannerDepsInfo" Background="{StaticResource BgSurfaceBrush}" BorderBrush="{StaticResource BorderSubtleBrush}"
                    BorderThickness="1" CornerRadius="5" Padding="10,5" Margin="0,0,0,6" Visibility="Collapsed">
                <TextBlock x:Name="TxtDepsInfo" FontSize="11.5" Foreground="{StaticResource TextSecondaryBrush}" TextWrapping="Wrap"/>
            </Border>
        </StackPanel>

        <!-- Scrollable, Selectable Description Card -->
        <Border Grid.Row="3" Margin="16,8,16,12" Background="{StaticResource BgInputBrush}"
                BorderBrush="{StaticResource BorderSubtleBrush}" BorderThickness="1" CornerRadius="6" ClipToBounds="True">
            <Grid>
                <Grid.RowDefinitions>
                    <RowDefinition Height="34"/>
                    <RowDefinition Height="*"/>
                </Grid.RowDefinitions>

                <Border Grid.Row="0" Background="{StaticResource BgSurfaceBrush}" BorderBrush="{StaticResource BorderSubtleBrush}" BorderThickness="0,0,0,1" Padding="12,0">
                    <DockPanel>
                        <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Center">
                            <TextBlock x:Name="TxtDescStatus" FontSize="11" Foreground="{StaticResource TextMutedBrush}" VerticalAlignment="Center" Margin="0,0,8,0"/>
                            <Button x:Name="BtnTranslate" Style="{StaticResource SmallButton}" Margin="0,0,6,0" Click="Translate_Click"/>
                            <Button x:Name="BtnCopyBody" Style="{StaticResource SmallButton}" Click="CopyBody_Click"/>
                        </StackPanel>
                        <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                            <TextBlock x:Name="LblDescTitle" FontSize="12" FontWeight="SemiBold" VerticalAlignment="Center"/>
                            <Border x:Name="PillLangState" Background="{StaticResource AccentPillBrush}" CornerRadius="3" Padding="6,1" Margin="8,0,0,0" VerticalAlignment="Center" Visibility="Collapsed">
                                <TextBlock x:Name="TxtLangState" FontSize="10" FontWeight="SemiBold" Foreground="{StaticResource AccentBrush}"/>
                            </Border>
                        </StackPanel>
                    </DockPanel>
                </Border>

                <TextBox x:Name="TxtDescription" Grid.Row="1"
                         IsReadOnly="True" TextWrapping="Wrap" AcceptsReturn="True"
                         VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled"
                         Background="Transparent" BorderThickness="0" Padding="16,12"
                         FontSize="12.5" Foreground="{StaticResource TextPrimaryBrush}"
                         CaretBrush="{StaticResource AccentBrush}"
                         SelectionBrush="{StaticResource AccentBlueBrush}"
                         VerticalContentAlignment="Top">
                    <TextBox.Style>
                        <Style TargetType="TextBox">
                            <Setter Property="Template">
                                <Setter.Value>
                                    <ControlTemplate TargetType="TextBox">
                                        <ScrollViewer x:Name="PART_ContentHost" Focusable="False"
                                                      Padding="{TemplateBinding Padding}"
                                                      VerticalScrollBarVisibility="{TemplateBinding VerticalScrollBarVisibility}"
                                                      HorizontalScrollBarVisibility="{TemplateBinding HorizontalScrollBarVisibility}"/>
                                    </ControlTemplate>
                                </Setter.Value>
                            </Setter>
                        </Style>
                    </TextBox.Style>
                </TextBox>
            </Grid>
        </Border>

        <!-- Bottom Action Bar -->
        <Border Grid.Row="4" Background="{StaticResource BgSurfaceBrush}" BorderBrush="{StaticResource BorderSubtleBrush}" BorderThickness="0,1,0,0" Padding="16,0">
            <DockPanel>
                <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Center">
                    <Button x:Name="BtnClose" Style="{StaticResource PrimaryButton}" MinWidth="78" Click="Close_Click"/>
                </StackPanel>
                <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                    <Button x:Name="BtnHomepage" Margin="0,0,8,0" Click="Homepage_Click"/>
                    <Button x:Name="BtnOpenLocation" Margin="0,0,8,0" Click="OpenLocation_Click"/>
                    <Button x:Name="BtnCopyIdBottom" Click="CopyId_Click"/>
                </StackPanel>
            </DockPanel>
        </Border>
    </Grid>
</Window>
'@

# 2. Source-agnostic ModDetailsWindow.xaml.cs
$csCode = @'
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;

namespace BrotatoModManager.UI.Views;

public partial class ModDetailsWindow : Window
{
    private readonly InstalledModRow _mod;
    private readonly Action? _onOpenHomepage;
    private readonly Action? _onOpenLocation;
    private readonly Action<ToastKind, string>? _onNotify;
    private readonly bool _en;
    private readonly string _cleanId;
    private bool _isTranslating;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public ModDetailsWindow(
        InstalledModRow mod,
        Action? onOpenHomepage = null,
        Action? onOpenLocation = null,
        Action<ToastKind, string>? onNotify = null)
    {
        InitializeComponent();
        _mod = mod;
        _onOpenHomepage = onOpenHomepage;
        _onOpenLocation = onOpenLocation;
        _onNotify = onNotify;
        _en = Loc.Instance.IsEnglish;
        _cleanId = CleanInternalId(_mod.ModId);

__SRC_INIT__
        Populate();
    }

    private static string CleanInternalId(string id)
    {
        if (id.StartsWith("__loose__:", StringComparison.Ordinal)) return id["__loose__:".Length..];
        if (id.StartsWith("__ue4ss__:", StringComparison.Ordinal)) return id["__ue4ss__:".Length..];
        return id;
    }

    private string ResolveIdLabel()
    {
        if (_mod.IsWorkshopId) return _en ? "Workshop ID" : "工坊 ID";
        if (_mod.SourceLabel.Equals("Thunderstore", StringComparison.OrdinalIgnoreCase)) return _en ? "Package" : "包标识";
        return _en ? "Identifier" : "Mod 标识";
    }

    private void Populate()
    {
        Title = $"{_mod.Title} - Workshop Studio";

        TxtTitle.Text = _mod.Title;
        TxtAuthor.Text = _en ? $"by {_mod.Author}" : $"作者：{_mod.Author}";

        TxtStatus.Text = _mod.IsEnabled ? (_en ? "Enabled" : "已启用") : (_en ? "Disabled" : "已禁用");
        if (!_mod.IsEnabled)
        {
            PillStatus.Background = (Brush)FindResource("BgElevatedBrush");
            TxtStatus.Foreground = (Brush)FindResource("TextMutedBrush");
        }

        TxtVersion.Text = _mod.ManifestVersion is "-" or "" ? "N/A" : $"v{_mod.ManifestVersion.TrimStart('v', 'V')}";
        TxtSource.Text = _mod.SourceLabel;

        var compat = _mod.GameCompatSummary;
        if (!string.IsNullOrWhiteSpace(compat) && compat != "-")
        {
            TxtCompatBadge.Text = compat;
            PillCompat.Visibility = Visibility.Visible;
        }

        if (_mod.HasUpdate)
        {
            PillUpdate.Visibility = Visibility.Visible;
            TxtUpdate.Text = _en ? "Update Available" : "有可用更新";
        }

        if (_mod.Thumbnail is not null)
        {
            ImgCover.Source = _mod.Thumbnail;
            FallbackIcon.Visibility = Visibility.Collapsed;
        }

        if (_mod.HasTags)
        {
            TagsList.ItemsSource = _mod.Tags;
            TagsList.Visibility = Visibility.Visible;
        }

        if (_mod.Subscriptions > 0)
        {
            TxtSubsCount.Text = _mod.Subscriptions >= 10000
                ? $"{_mod.Subscriptions / 10000.0:F1}w"
                : $"{_mod.Subscriptions:N0}";
            LblSubs.Text = _en ? "Subscriptions" : "订阅数";
            SubsCard.Visibility = Visibility.Visible;
        }

        // Universal metadata strip
        LblModId.Text = ResolveIdLabel();
        BtnCopyIdInline.Content = _cleanId;
        BtnCopyIdInline.ToolTip = _en ? $"Click to copy: {_cleanId}" : $"点击复制：{_cleanId}";

        LblEntryFile.Text = _en ? "Primary File" : "主文件 / 入口";
        var entry = _mod.PrimaryFilename;
        TxtEntryFile.Text = entry;
        TxtEntryFile.ToolTip = entry;

        LblSize.Text = _en ? "Size / Files" : "大小 / 文件数";
        string sizeStr = FormatSize(_mod.SizeBytes);
        TxtSizeFiles.Text = _mod.FileCount > 0
            ? (_en ? $"{sizeStr} · {_mod.FileCount} files" : $"{sizeStr} · {_mod.FileCount} 个文件")
            : sizeStr;

        LblUpdated.Text = _en ? "Last Updated" : "最近更新";
        TxtUpdated.Text = _mod.TimeUpdatedText;

        // Warnings / dependencies
        if (_mod.HasMissingDependencies)
        {
            BannerMissingDeps.Visibility = Visibility.Visible;
            TxtMissingDeps.Text = _mod.MissingDepsWarning;
        }
        if (_mod.HasSyncIssue)
        {
            BannerSyncIssue.Visibility = Visibility.Visible;
            TxtSyncIssue.Text = (_en ? "Sync issue: " : "同步异常：") + _mod.SyncIssueTooltip;
        }
        var deps = _mod.DependenciesSummary;
        if (!string.IsNullOrWhiteSpace(deps) && deps != "无" && deps != "None")
        {
            BannerDepsInfo.Visibility = Visibility.Visible;
            TxtDepsInfo.Text = (_en ? "Dependencies: " : "前置依赖：") + deps;
        }

        LblDescTitle.Text = _en ? "Description" : "详细介绍";
        BtnCopyBody.Content = _en ? "Copy Text" : "复制正文";
        RefreshDescriptionView();

        BtnHomepage.Content = Loc.Instance.BtnViewHomepage;
        BtnHomepage.IsEnabled = _onOpenHomepage is not null && _mod.WebUrl is not null;
        BtnHomepage.ToolTip = _mod.WebUrl;

        BtnOpenLocation.Content = _en ? "Open Location" : "打开所在位置";
        BtnOpenLocation.IsEnabled = _onOpenLocation is not null && !string.IsNullOrWhiteSpace(_mod.Info.WsDir);
        BtnOpenLocation.ToolTip = _mod.Info.WsDir;

        BtnCopyIdBottom.Content = _en ? $"Copy {ResolveIdLabel()}" : $"复制{ResolveIdLabel()}";
        BtnClose.Content = Loc.Instance.BtnClose;
    }

    private void RefreshDescriptionView()
    {
        bool hasDesc = _mod.HasRealDescription;
        TxtDescription.Text = hasDesc
            ? _mod.DisplayDescription
            : (_en ? "No description available for this mod." : "该 Mod 暂无详细介绍。");
        TxtDescription.Foreground = (Brush)FindResource(hasDesc ? "TextPrimaryBrush" : "TextMutedBrush");

        BtnTranslate.IsEnabled = hasDesc && !_isTranslating;
        BtnTranslate.Content = _mod.ShowTranslated && !string.IsNullOrWhiteSpace(_mod.TranslatedDescription)
            ? (_en ? "Show Original" : "显示原文")
            : (_en ? "Translate" : "翻译");
        BtnCopyBody.IsEnabled = hasDesc;

        if (_mod.ShowTranslated && !string.IsNullOrWhiteSpace(_mod.TranslatedDescription))
        {
            PillLangState.Visibility = Visibility.Visible;
            TxtLangState.Text = _en ? "Translated" : "已翻译";
        }
        else
        {
            PillLangState.Visibility = Visibility.Collapsed;
        }
    }

    private async void Translate_Click(object sender, RoutedEventArgs e)
    {
        if (_isTranslating || !_mod.HasRealDescription) return;

        if (!string.IsNullOrWhiteSpace(_mod.TranslatedDescription))
        {
            _mod.ShowTranslated = !_mod.ShowTranslated;
            TxtDescStatus.Text = "";
            RefreshDescriptionView();
            return;
        }

        _isTranslating = true;
        BtnTranslate.IsEnabled = false;
        TxtDescStatus.Foreground = (Brush)FindResource("AccentBrush");
        TxtDescStatus.Text = _en ? "Translating..." : "正在翻译...";
        try
        {
            _mod.TranslatedDescription = await TextTranslatorService.TranslateAsync(
                _mod.OriginalDescription,
                UiSettings.Load().TranslateTargetCode);
            _mod.ShowTranslated = true;
            TxtDescStatus.Text = "";
        }
        catch (Exception ex)
        {
            TxtDescStatus.Foreground = (Brush)FindResource("WarningTextBrush");
            TxtDescStatus.Text = _en ? $"Failed: {ex.Message}" : $"翻译失败：{ex.Message}";
        }
        finally
        {
            _isTranslating = false;
            RefreshDescriptionView();
        }
    }

    private void CopyId_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_cleanId);
            BtnCopyIdInline.Content = _en ? $"{_cleanId} (Copied)" : $"{_cleanId} ✓";
            _onNotify?.Invoke(ToastKind.Info, _en ? $"Copied: {_cleanId}" : $"已复制：{_cleanId}");
        }
        catch { }
    }

    private void CopyBody_Click(object sender, RoutedEventArgs e)
    {
        if (!_mod.HasRealDescription) return;
        try
        {
            Clipboard.SetText(_mod.DisplayDescription);
            TxtDescStatus.Foreground = (Brush)FindResource("SuccessBrush");
            TxtDescStatus.Text = _en ? "Copied ✓" : "已复制 ✓";
        }
        catch { }
    }

    private void Homepage_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _onOpenHomepage?.Invoke();
    }

    private void OpenLocation_Click(object sender, RoutedEventArgs e) => _onOpenLocation?.Invoke();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB" };
        double size = bytes;
        int idx = 0;
        while (size >= 1024 && idx < units.Length - 1) { size /= 1024; idx++; }
        return $"{size:F2} {units[idx]}";
    }
}
'@
$csCode = $csCode.Replace('__SRC_INIT__', $srcInitBlock)
Write-Utf8NoBom (Join-Path $uiDir 'Views\ModDetailsWindow.xaml.cs') $csCode

# 3. Clean hardcoded "Steam Workshop" title & improve non-Steam bottom button in DownloadModWindow
$dlXamlPath = Join-Path $uiDir 'Views\DownloadModWindow.xaml'
$dlXaml = Read-Norm $dlXamlPath
$dlXaml = $dlXaml.Replace('Text="Steam Workshop"', 'Text="{Binding DlTabWorkshop, Source={x:Static infra:Loc.Instance}}"')
Write-Crlf $dlXamlPath $dlXaml
Write-Host "[PATCH] Views\DownloadModWindow.xaml" -ForegroundColor Cyan

$dlCsPath = Join-Path $uiDir 'Views\DownloadModWindow.xaml.cs'
$dlCs = Read-Norm $dlCsPath
$dlCs = $dlCs.Replace('string.IsNullOrWhiteSpace(title) ? "Steam Workshop" : title', 'string.IsNullOrWhiteSpace(title) ? Loc.Instance.DlTabWorkshop : title')

$oldBtnState = @'
        if (TabWorkshop.IsChecked == true)
        {
            var detected = _detectedModId ?? _detectedThunderstorePkg;
            BtnConfirmInstall.IsEnabled = !string.IsNullOrEmpty(detected);
            BtnConfirmInstall.Content = string.IsNullOrEmpty(detected)
                ? Loc.Instance.DlInstallPage
                : $"{Loc.Instance.DlInstallPage} ({detected})";
        }
'@.Replace("`r`n", "`n")

$newBtnState = @'
        if (TabWorkshop.IsChecked == true)
        {
            var detected = _detectedModId ?? _detectedThunderstorePkg;
            BtnConfirmInstall.IsEnabled = !string.IsNullOrEmpty(detected);
            if (!string.IsNullOrEmpty(detected))
            {
                BtnConfirmInstall.Content = $"{Loc.Instance.DlInstallPage} ({detected})";
                BtnConfirmInstall.ToolTip = null;
            }
            else
            {
                bool isExternalSite = !_activeUrl.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase) &&
                                      !_activeUrl.Contains("thunderstore.io", StringComparison.OrdinalIgnoreCase);
                BtnConfirmInstall.Content = isExternalSite
                    ? (Loc.Instance.IsEnglish ? "Auto-Install on Download" : "点网页下载自动接管")
                    : Loc.Instance.DlInstallPage;
                BtnConfirmInstall.ToolTip = isExternalSite
                    ? (Loc.Instance.IsEnglish
                        ? "Click Download on this site (.zip/.pak/.tmod/.dll/.pck) to install automatically."
                        : "直接点击网页上的下载按钮（支持 .zip / .pak / .tmod / .dll / .pck），工具会自动接管安装。")
                    : null;
            }
        }
'@.Replace("`r`n", "`n")

if ($dlCs.Contains($oldBtnState)) {
    $dlCs = $dlCs.Replace($oldBtnState, $newBtnState)
}
Write-Crlf $dlCsPath $dlCs
Write-Host "[PATCH] Views\DownloadModWindow.xaml.cs" -ForegroundColor Cyan

# 4. Build UI project
dotnet build (Join-Path $uiDir 'BrotatoModManager.UI.csproj') -c Debug
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

Write-Host "`n[DONE] ModDetailsWindow & DownloadModWindow generalized for all platforms." -ForegroundColor Green