namespace Bazaar.Client.Focus;

/// <summary>
/// A selectable that also takes a few keys of its own in Normal mode (doc 100 section 3.3.1): keys that no motion, reserved key or
/// mnemonic uses, such as <c>+</c> and <c>-</c> to zoom the Constellation. The root key layer offers such a key only while the region
/// is active and nothing is pending, and never offers a letter or a digit.
/// </summary>
public interface ISelectableKeys
{
    /// <summary>Carries out <paramref name="key"/> and returns true, or returns false when the pane has no use for it.</summary>
    bool TryHandleKey(char key);
}
