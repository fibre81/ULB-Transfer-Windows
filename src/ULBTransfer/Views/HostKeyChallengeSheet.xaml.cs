using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

/// <summary>SFTP host-key challenge (TOFU): shows host/port/fingerprint and asks
/// the user to approve or refuse the key before the connection proceeds.</summary>
public sealed partial class HostKeyChallengeSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public HostKeyChallengeSheet()
    {
        InitializeComponent();
        WarningText.Text = L.Get("HostKey.Warning");
        HintText.Text = L.Get("HostKey.Hint");
        BtnApprove.Content = L.Get("HostKey.Approve");
        BtnDeny.Content = L.Get("HostKey.Deny");
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        if (VM.HostKeyChallenge is { } state)
        {
            var c = state.Challenge;
            HostText.Text = L.Fmt("HostKey.Host", c.Host, c.Port);
            if (c.IsMismatch)
            {
                WarningText.Text = L.Get("HostKey.MismatchWarning");
                WarningText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Crimson);
                var fp = L.Fmt("HostKey.Fingerprint", c.FingerprintSha256);
                if (!string.IsNullOrEmpty(c.PreviousFingerprint))
                    fp = L.Fmt("HostKey.PreviousFingerprint", c.PreviousFingerprint) + "\n" + fp;
                FingerprintText.Text = fp;
                HintText.Text = L.Get("HostKey.MismatchHint");
            }
            else
            {
                WarningText.Text = L.Get("HostKey.Warning");
                FingerprintText.Text = L.Fmt("HostKey.Fingerprint", c.FingerprintSha256);
                HintText.Text = L.Get("HostKey.Hint");
            }
        }
    }

    private void OnApproveClick(object sender, RoutedEventArgs e) => VM.DecideHostKey(approve: true);
    private void OnDenyClick(object sender, RoutedEventArgs e) => VM.DecideHostKey(approve: false);
}
