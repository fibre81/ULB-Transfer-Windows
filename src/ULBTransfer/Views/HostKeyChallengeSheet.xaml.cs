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
            FingerprintText.Text = L.Fmt("HostKey.Fingerprint", c.FingerprintSha256);
        }
    }

    private void OnApproveClick(object sender, RoutedEventArgs e) => VM.DecideHostKey(approve: true);
    private void OnDenyClick(object sender, RoutedEventArgs e) => VM.DecideHostKey(approve: false);
}
