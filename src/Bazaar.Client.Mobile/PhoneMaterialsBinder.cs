using Avalonia.Threading;
using Bazaar.Client.Materials;
using Bazaar.Client.Settings;

namespace Bazaar.Client.Mobile;

/// <summary>
/// Keeps the phone chrome's materials current (doc 93 Materials; doc 101 section 6.1): it applies the material policy to the shell once
/// at start (<see cref="PhoneShell.ApplyMaterials"/>), again after the person changes <c>client.materials</c>, and again when the head
/// calls <see cref="Refresh"/> because the app resumed (battery saver or the system settings may have changed meanwhile). So reduced
/// transparency, battery saver and an opaque choice reach the strip, the radial and sheets. The head owns the policy and the source.
/// </summary>
public sealed class PhoneMaterialsBinder : IDisposable
{
    private readonly PhoneShell _shell;
    private readonly IMaterialPolicy _policy;
    private readonly IClientSettings? _settings;
    private readonly Action? _refreshEnvironment;
    private readonly Action<Action> _post;
    private bool _disposed;

    /// <param name="shell">The phone shell whose chrome follows the policy.</param>
    /// <param name="policy">The material policy over the head's environment source (on Android, <c>MaterialPolicy</c> over <c>AndroidMaterialEnvironmentSource</c>).</param>
    /// <param name="settings">The client settings; a change of <c>client.materials</c> applies the policy again. Null follows no setting.</param>
    /// <param name="refreshEnvironment">Drops the source's cached OS reading, so <see cref="Refresh"/> sees the system as it is now. Null skips it.</param>
    /// <param name="post">Runs an action on the UI thread after work already queued there; null uses the Avalonia dispatcher. The settings
    /// binder writes the new level to the source through the same queue, so the policy is read after it.</param>
    public PhoneMaterialsBinder(PhoneShell shell, IMaterialPolicy policy, IClientSettings? settings = null, Action? refreshEnvironment = null, Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(policy);
        _shell = shell;
        _policy = policy;
        _settings = settings;
        _refreshEnvironment = refreshEnvironment;
        _post = post ?? (action => Dispatcher.UIThread.Post(action));

        Apply();
        if (_settings is not null)
        {
            _settings.Changed += OnSettingChanged;
        }
    }

    /// <summary>Reads the environment again and applies the policy. The head calls it when the app resumes.</summary>
    public void Refresh() => _post(() =>
    {
        if (_disposed)
        {
            return;
        }

        _refreshEnvironment?.Invoke();
        Apply();
    });

    /// <summary>Stops following the settings.</summary>
    public void Dispose()
    {
        _disposed = true;
        if (_settings is not null)
        {
            _settings.Changed -= OnSettingChanged;
        }
    }

    private void OnSettingChanged(object? sender, ClientSettingChangedEventArgs e)
    {
        if (e.Key != MaterialSettings.Key)
        {
            return;
        }

        _post(() =>
        {
            if (!_disposed)
            {
                Apply();
            }
        });
    }

    private void Apply() => _shell.ApplyMaterials(_policy);
}
