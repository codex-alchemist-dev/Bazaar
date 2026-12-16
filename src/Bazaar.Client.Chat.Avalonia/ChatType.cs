using Avalonia;
using Avalonia.Controls;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>What a piece of chat text is, which decides its size on the desktop ramp and on the phone ramp.</summary>
internal enum ChatTypeRole
{
    /// <summary>Message text, the author's name, the draft: <c>font.size.body</c>; on the phone <c>font.size.phone.body</c>.</summary>
    Body,

    /// <summary>A badge's words: <c>font.size.label</c>; on the phone <c>font.size.phone.small</c>.</summary>
    Label,

    /// <summary>A time, a date separator, the typing line: <c>font.size.caption</c>; on the phone <c>font.size.phone.small</c>.</summary>
    Caption,

    /// <summary>A machine value on its own (the cost chip): <c>font.size.mono</c>; on the phone <c>font.size.phone.small</c>.</summary>
    Mono,

    /// <summary>A code span inside message text: <c>font.size.mono</c>; on the phone the message's own <c>font.size.phone.body</c>.</summary>
    InlineMono,
}

/// <summary>
/// The chat's type sizes, desktop or phone (doc 101 section 6.1: phone views read only the phone type tokens). Which ramp applies follows
/// <see cref="ThemeVisuals.IsPhoneProperty"/> on the text's anchor, live, so a chat view built before it is placed in the phone shell takes
/// the phone sizes once it is there, and a theme switch resizes it either way.
/// </summary>
internal static class ChatType
{
    /// <summary>The desktop token of <paramref name="role"/>.</summary>
    public static string DesktopToken(ChatTypeRole role) => role switch
    {
        ChatTypeRole.Body => "font.size.body",
        ChatTypeRole.Label => "font.size.label",
        ChatTypeRole.Caption => "font.size.caption",
        _ => "font.size.mono",
    };

    /// <summary>The phone token of <paramref name="role"/>.</summary>
    public static string PhoneToken(ChatTypeRole role) => role is ChatTypeRole.Body or ChatTypeRole.InlineMono
        ? "font.size.phone.body"
        : "font.size.phone.small";

    /// <summary>Applies the size of <paramref name="role"/> to <paramref name="text"/>'s font size now and whenever the ramp or the theme changes.</summary>
    public static IDisposable Size(TextBlock text, ChatTypeRole role)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Bind(text, role, size => text.FontSize = size);
    }

    /// <summary>
    /// Calls <paramref name="apply"/> with the size of <paramref name="role"/> for <paramref name="anchor"/>: its phone token while the anchor
    /// is in phone UI, else its desktop token. Dispose the result to stop following.
    /// </summary>
    public static IDisposable Bind(Control anchor, ChatTypeRole role, Action<double> apply)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(apply);
        var state = new Ramp(apply,
            DesktopFallback(role),
            role is ChatTypeRole.Body or ChatTypeRole.InlineMono ? ThemeVisuals.PhoneBodySize : ThemeVisuals.PhoneSmallSize);
        return state.Follow(anchor, DesktopToken(role), PhoneToken(role));
    }

    /// <summary>
    /// Gives running text the phone body line height (<c>font.lineheight.phone.body</c>) while it is in phone UI, and the face's own line
    /// height on the desktop, live.
    /// </summary>
    public static IDisposable Lines(TextBlock text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // NaN is the text block's own default: the face's line height.
        var state = new Ramp(height => text.LineHeight = height, double.NaN, ThemeVisuals.PhoneBodyLineHeight);
        return state.Follow(text, null, "font.lineheight.phone.body");
    }

    private static double DesktopFallback(ChatTypeRole role) => role switch
    {
        ChatTypeRole.Body => ThemeVisuals.BodySize,
        ChatTypeRole.Label => ThemeVisuals.LabelSize,
        ChatTypeRole.Caption => ThemeVisuals.CaptionSize,
        _ => ThemeVisuals.MonoSize,
    };

    // The two candidate values and the phone flag; the chosen one is applied whenever any of them changes, and only when it changed.
    private sealed class Ramp(Action<double> apply, double desktop, double phone)
    {
        private double _desktop = desktop;
        private double _phone = phone;
        private bool _isPhone;
        private double? _shown;

        public Subscriptions Follow(Control anchor, string? desktopToken, string phoneToken)
        {
            var subscriptions = new List<IDisposable>(3);
            if (desktopToken is not null) subscriptions.Add(ThemeBinding.BindLength(anchor, desktopToken, v => { _desktop = v; Apply(); }));
            subscriptions.Add(ThemeBinding.BindLength(anchor, phoneToken, v => { _phone = v; Apply(); }));
            subscriptions.Add(anchor.GetObservable(ThemeVisuals.IsPhoneProperty).Subscribe(new FlagObserver(v => { _isPhone = v; Apply(); })));
            Apply();
            return new Subscriptions(subscriptions);
        }

        private void Apply()
        {
            double value = _isPhone ? _phone : _desktop;
            if (_shown is { } shown && shown.Equals(value)) return;
            _shown = value;
            apply(value);
        }
    }

    private sealed class FlagObserver(Action<bool> onNext) : IObserver<bool>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(bool value) => onNext(value);
    }

    private sealed class Subscriptions(List<IDisposable> items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items) item.Dispose();
        }
    }
}
