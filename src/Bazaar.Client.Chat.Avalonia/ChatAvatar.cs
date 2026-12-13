using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// The avatar at the head of an author group: the shared <see cref="ThemeVisuals.Avatar"/> block (initials inside a 2 px ring in the
/// member's hue; an agent is a rounded square). Clicking it opens the author's profile card through <see cref="ChatView.AuthorSelected"/>.
/// </summary>
public sealed class ChatAvatar : Border
{
    /// <summary>The avatar's outer size, ring included: 32 px, on the 4 px grid.</summary>
    public const double AvatarSize = 32;

    public static readonly StyledProperty<string?> DisplayNameProperty = AvaloniaProperty.Register<ChatAvatar, string?>(nameof(DisplayName));

    public static readonly StyledProperty<string?> InitialsProperty = AvaloniaProperty.Register<ChatAvatar, string?>(nameof(Initials));

    public static readonly StyledProperty<int> HueProperty = AvaloniaProperty.Register<ChatAvatar, int>(nameof(Hue));

    public static readonly StyledProperty<bool> IsAgentProperty = AvaloniaProperty.Register<ChatAvatar, bool>(nameof(IsAgent));

    public ChatAvatar()
    {
        Width = AvatarSize;
        Height = AvatarSize;
        VerticalAlignment = VerticalAlignment.Top;
        HorizontalAlignment = HorizontalAlignment.Left;
        Cursor = new Cursor(StandardCursorType.Hand);
        Rebuild();
    }

    /// <summary>The author's display name, without the agent marker; the initials come from it.</summary>
    public string? DisplayName
    {
        get => GetValue(DisplayNameProperty);
        set => SetValue(DisplayNameProperty, value);
    }

    /// <summary>
    /// Letters to draw instead of the ones the block takes from <see cref="DisplayName"/>, for a caller that has its own (a chat's
    /// initials in the rail). Null draws the block's initials.
    /// </summary>
    public string? Initials
    {
        get => GetValue(InitialsProperty);
        set => SetValue(InitialsProperty, value);
    }

    /// <summary>The member's hue index; it wraps at 12 (<see cref="ThemeVisuals.HueToken"/>).</summary>
    public int Hue
    {
        get => GetValue(HueProperty);
        set => SetValue(HueProperty, value);
    }

    /// <summary>True for an agent, drawn as a rounded square.</summary>
    public bool IsAgent
    {
        get => GetValue(IsAgentProperty);
        set => SetValue(IsAgentProperty, value);
    }

    /// <summary>The hue token the ring is drawn in, for tests.</summary>
    public string RingToken => ThemeVisuals.HueToken(Hue);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DisplayNameProperty || change.Property == InitialsProperty || change.Property == HueProperty || change.Property == IsAgentProperty) Rebuild();
    }

    private void Rebuild()
    {
        string name = !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName : !string.IsNullOrWhiteSpace(Initials) ? Initials : "?";
        var avatar = ThemeVisuals.Avatar(name, Hue, AvatarSize, IsAgent);
        if (!string.IsNullOrWhiteSpace(Initials) && avatar.Child is Border { Child: TextBlock letters }) letters.Text = Initials;
        Child = avatar;
        // Only a person or agent has a profile; a caller that shows a chat's initials names the control itself.
        AutomationProperties.SetName(this, string.IsNullOrWhiteSpace(DisplayName) ? null : "Open the profile of " + DisplayName);
    }
}
