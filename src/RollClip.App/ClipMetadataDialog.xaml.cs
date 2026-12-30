using System.Windows;
using RollClip.Core;

namespace RollClip.App;

public partial class ClipMetadataDialog : Window
{
    internal string ClipTitle { get; private set; } = "";
    internal string? ClipGame { get; private set; }
    internal string[] ClipTags { get; private set; } = [];
    internal string? ClipNotes { get; private set; }

    internal ClipMetadataDialog(Clip clip, bool english)
    {
        InitializeComponent();
        EnglishUi.ApplyLanguage(english);
        TitleBox.Text = clip.Name;
        GameBox.Text = clip.Game ?? "";
        TagsBox.Text = clip.Tags is { Length: > 0 } ? string.Join(", ", clip.Tags) : "";
        NotesBox.Text = clip.Notes ?? "";
    }

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        WindowBackdrop.Apply(this, enableSystemBackdrop: false);
    }

    private void Save_Click(object sender, RoutedEventArgs args)
    {
        var title = TitleBox.Text.Trim();
        if (title.Length == 0)
        {
            MotionCraft.ShakeError(TitleBox);
            TitleBox.Focus();
            return;
        }
        ClipTitle = title;
        ClipGame = string.IsNullOrWhiteSpace(GameBox.Text) ? null : GameBox.Text.Trim();
        ClipTags = ClipStore.ParseTagsInput(TagsBox.Text);
        ClipNotes = string.IsNullOrWhiteSpace(NotesBox.Text) ? null : NotesBox.Text.Trim();
        DialogResult = true;
    }
}
