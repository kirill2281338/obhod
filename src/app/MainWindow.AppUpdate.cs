using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Obhod.Core;

namespace Obhod;

public partial class MainWindow
{
    private static readonly Version InstalledAppVersion = new(typeof(MainWindow).Assembly.GetName().Version!.ToString(3));
    private AppUpdater.Release? _appRelease;
    private bool HasAppRelease => _appRelease != null;
    private bool _appCheckFailed, _appCheckPending, _appInstallBusy;
    private int _appCheckGeneration;

    private async Task CheckAppReleaseAsync()
    {
        var generation = ++_appCheckGeneration;
        _appCheckPending = true;
        UpdateAppVersionText();
        try
        {
            var release = await AppUpdater.LatestAsync(CancellationToken.None);
            if (generation != _appCheckGeneration) return;
            _appRelease = release;
            _appCheckFailed = false;
        }
        catch (Exception ex)
        {
            if (generation != _appCheckGeneration) return;
            _appRelease = null;
            _appCheckFailed = true;
            Log.Write("не удалось проверить версию обхода: " + ex.Message);
        }
        finally
        {
            if (generation == _appCheckGeneration)
            {
                _appCheckPending = false;
                UpdateAppVersionText();
            }
        }
    }

    private bool UpdateAppVersionText()
    {
        var release = _appRelease;
        bool newer = release != null && release.Version > InstalledAppVersion;
        string remote = _appCheckPending ? "проверяю…" : release?.Version.ToString() ?? (_appCheckFailed ? "не удалось проверить" : "—");
        AppVer.Text = $"установлено: {InstalledAppVersion}   ·   на github: {remote}";
        if (newer && release!.Download == null && !_appCheckPending) AppVer.Text += "   ·   нет проверенного установщика";
        AppUpdBtn.IsEnabled = newer && release!.Download != null && !_appCheckPending && !_appInstallBusy;
        AppUpdBtn.Content = _appInstallBusy ? "обновление…" : release != null && !newer ? "актуально" : "обновить";
        return newer;
    }

    private async void AppUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_appInstallBusy || _appCheckPending || _appRelease is not { Download: not null } release ||
            release.Version <= InstalledAppVersion || _exiting) return;
        _appInstallBusy = true;
        UpdateAppVersionText();
        using var cts = new CancellationTokenSource();
        void OnClosed(object? o, EventArgs args) => cts.Cancel();
        Closed += OnClosed;
        try
        {
            if (MessageBox.Show(this, $"Скачать обход {release.Version} из {AppUpdater.Repository} и открыть установщик? " +
                "При установке программа закроется, а активные подключения будут остановлены.",
                "Обновление обхода", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            AppUpdBarHost.Visibility = Visibility.Visible;
            var progress = new Progress<double>(p => AppUpdBar.Width = AppUpdBarHost.ActualWidth * p);
            var (process, path) = await AppUpdater.LaunchVerifiedAsync(release, progress, cts.Token);
            AppUpdBarHost.Visibility = Visibility.Collapsed;
            // Keep the app running if the user cancels the setup wizard. When installation begins,
            // setup signals ExitForUpdate and waits for our normal shutdown.
            try { using (process) await process.WaitForExitAsync(cts.Token); }
            finally { AppUpdater.TryDelete(path); }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Write("не удалось обновить обход: " + ex.Message);
            Toast("не удалось обновить обход: " + ex.Message);
        }
        finally
        {
            Closed -= OnClosed;
            _appInstallBusy = false;
            AppUpdBar.Width = 0;
            AppUpdBarHost.Visibility = Visibility.Collapsed;
            UpdateAppVersionText();
        }
    }
}
