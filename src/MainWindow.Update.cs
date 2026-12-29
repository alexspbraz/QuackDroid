using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace QuackDroid;

/// <summary>The About and updates part of the settings page.</summary>
public partial class MainWindow
{
    bool checkingUpdate, restartToUpdate;

    void ShowUpdates()
    {
        VersionText.Text = L.T("Version {0}", Update.Current.ToString(3));
        CheckAtStart.IsChecked = settings.CheckUpdates;
        InstallByItself.IsChecked = settings.AutoUpdate;
        CheckAtStart.Click += (_, _) => { settings.CheckUpdates = CheckAtStart.IsChecked == true; Store(); };
        InstallByItself.Click += (_, _) => { settings.AutoUpdate = InstallByItself.IsChecked == true; Store(); };
        Closed += (_, _) => Update.Apply(restartToUpdate);
        // Not the demo, nor the self-test, which never shows its window.
        if (Remember) Loaded += (_, _) =>
        {
            Task.Run(Update.Sweep);
            if (settings.CheckUpdates) LookForUpdate(asked: false);
        };
    }

    void CheckUpdateClicked(object sender, RoutedEventArgs e) => LookForUpdate(asked: true);

    void RestartClicked(object sender, RoutedEventArgs e)
    {
        // With work under way StopAndClose asks first, and takes this back if the answer is no.
        restartToUpdate = true;
        Close();
    }

    /// <param name="asked">By the button: says what it found either way, and downloads without the setting.</param>
    async void LookForUpdate(bool asked)
    {
        if (checkingUpdate) return;
        checkingUpdate = true;
        CheckButton.IsEnabled = false;
        try
        {
            if (Update.Waiting == null)
            {
                if (asked) UpdateText.Text = L.T("Looking for a new version…");
                if (await Update.Check(default) is not { } release)
                {
                    if (asked) UpdateText.Text = L.T("This is the newest version.");
                    return;
                }
                if (asked) Update.ForgetFailure();
                else if (release.Version == Update.Failed)
                {
                    UpdateText.Text = Status.Text = L.T("Version {0} could not be installed. Download it from GitHub.", release.Version.ToString(3));
                    return;
                }
                if (!Update.Possible())
                {
                    UpdateText.Text = Status.Text = L.T("Version {0} is available. This copy cannot update itself: download it from GitHub.", release.Version.ToString(3));
                    return;
                }
                if (!asked && !settings.AutoUpdate)
                {
                    UpdateText.Text = Status.Text = L.T("Version {0} is available. See Settings.", release.Version.ToString(3));
                    return;
                }
                UpdateText.Text = L.T("Downloading version {0}…", release.Version.ToString(3));
                // Off the window's thread: unpacking takes a second or more.
                await Task.Run(() => Update.Download(release, default));
            }
            UpdateText.Text = Status.Text = L.T("Version {0} is ready. It is installed when you close the app.", Update.Waiting.ToString(3));
            RestartButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException or InvalidDataException)
        {
            // No network at start is not worth a word.
            UpdateText.Text = asked ? L.T("Could not check for updates.") + " " + ex.Message : "";
        }
        finally
        {
            checkingUpdate = false;
            CheckButton.IsEnabled = true;
        }
    }
}
