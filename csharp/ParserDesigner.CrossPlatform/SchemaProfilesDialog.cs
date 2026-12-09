using Avalonia;
using Avalonia.Controls;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

/// <summary>Lists schema profiles and edits local ones as JSON. The documented built-in profile is read-only.</summary>
internal sealed class SchemaProfilesDialog : Window
{
    private readonly SchemaProfileStore store;
    private readonly ListBox list = new();
    private readonly AvaloniaEdit.TextEditor editor = Ui.Editor();
    private readonly TextBlock status = Ui.Label("");
    private List<SchemaProfile> profiles = [];

    internal SchemaProfilesDialog(SchemaProfileStore store, string? selected = null)
    {
        this.store = store;
        Ui.Setup(this, "Schema profiles", 1100, 760);
        Ui.Tip(editor, "Profile JSON: Name, Description and Fields (Field, Type, MaxLength, Min, Max, AllowedValues). Null limits are not checked.");
        list.SelectionChanged += (_, _) => ShowSelected();
        Content = new Border
        {
            Padding = new Thickness(16),
            Child = Ui.Rows("Auto,*,Auto,Auto",
                Ui.Label("A profile describes the event schema of one connector or destination version. Event preview checks each resolved field against the selected profile: length, whole-number range, IP and MAC syntax, timestamps and allowed values. " +
                    "Copy the documented profile, rename it (for example \"Target schema 7.x\") and adjust the limits you have verified. Profiles are saved in " + store.Path + "."),
                Ui.Columns("280,*", list, editor),
                status,
                Ui.Bar(
                    Ui.AsyncButton("Copy as new", () => Ui.Guard(this, CopyAsync), "Create a local profile from the selected one."),
                    Ui.AsyncButton("Save profile", () => Ui.Guard(this, SaveAsync), "Validate and save the edited local profile."),
                    Ui.AsyncButton("Delete", () => Ui.Guard(this, DeleteAsync), "Delete the selected local profile."),
                    Ui.Button("Close", () => Close()),
                    Ui.Help(this, "schema-profiles")))
        };
        Ui.HelpKey(this, "schema-profiles");
        Reload(selected);
    }

    private SchemaProfile? Selected => list.SelectedIndex >= 0 && list.SelectedIndex < profiles.Count ? profiles[list.SelectedIndex] : null;

    private void Reload(string? select)
    {
        profiles = store.Load().ToList();
        list.ItemsSource = profiles.Select(p => p.BuiltIn ? p.Name + " · built-in" : p.Name).ToArray();
        int index = profiles.FindIndex(p => p.Name == select);
        list.SelectedIndex = index >= 0 ? index : 0;
    }

    private void ShowSelected()
    {
        if (Selected is not { } profile)
            return;
        Ui.Reset(editor, SchemaProfileStore.ToJson(profile));
        editor.IsReadOnly = profile.BuiltIn;
        status.Text = profile.BuiltIn
            ? $"Built-in, read-only · {profile.Fields.Count} fields. Copy as new to edit."
            : $"Local profile · {profile.Fields.Count} fields.";
    }

    private Task CopyAsync()
    {
        if (Selected is not { } source)
            return Task.CompletedTask;
        string name = source.Name + " (copy)";
        for (int n = 2; profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++)
            name = $"{source.Name} (copy {n})";
        var copy = source with
        {
            Name = name,
            BuiltIn = false
        };
        store.Save([.. profiles.Where(p => !p.BuiltIn), copy]);
        Reload(name);
        status.Text = $"Created '{name}'. Edit the JSON and Save profile.";
        return Task.CompletedTask;
    }

    private Task SaveAsync()
    {
        if (Selected is not { BuiltIn: false } current)
            throw new InvalidOperationException("The built-in profile is read-only. Copy it as new first.");
        var edited = SchemaProfileStore.Parse(editor.Text);
        store.Save(profiles.Where(p => !p.BuiltIn).Select(p => p.Name == current.Name ? edited : p).ToList());
        Reload(edited.Name);
        status.Text = $"Saved '{edited.Name}'.";
        return Task.CompletedTask;
    }

    private async Task DeleteAsync()
    {
        if (Selected is not { BuiltIn: false } current)
            throw new InvalidOperationException("The built-in profile cannot be deleted.");
        if (await Ui.Ask(this, "Delete profile", $"Delete the local profile '{current.Name}'?", "Delete", "Cancel") != "Delete")
            return;
        store.Save(profiles.Where(p => !p.BuiltIn && p.Name != current.Name).ToList());
        Reload(null);
        status.Text = $"Deleted '{current.Name}'.";
    }
}
