using New_SSQE.Misc;
using New_SSQE.NewGUI.Windows;
using New_SSQE.Preferences;
using New_SSQE.Services;

namespace New_SSQE.NewMaps
{
    // Named patterns kept as one file each in the 'patterns' folder, so they can be shared and outlive the 10 keybind slots
    internal static class PatternLibrary
    {
        private const string Extension = ".sspattern";
        private const string Empty = "(no patterns)";

        public static string Folder => Assets.Validate(Assets.ThisAt("patterns"));

        // Backs the library's list button: Possible holds the saved names, Current the chosen one
        public static readonly Setting<ListSetting> Selection = new ListSetting(0, Empty);

        public static bool HasSelection => Selection.Value.Current != Empty;

        public static void Refresh(string? select = null)
        {
            string[] names = Directory.GetFiles(Folder, "*" + Extension)
                .Select(Path.GetFileNameWithoutExtension)
                .OfType<string>()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            ListSetting list = Selection.Value;
            string previous = select ?? list.Current;

            list.Possible = names.Length > 0 ? names : [Empty];
            list.Current = list.Possible.Contains(previous) ? previous : list.Possible[0];
        }

        private static string Sanitize(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string clean = new(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());

            return clean.Trim('.', ' ');
        }

        public static void SaveSelected(string name)
        {
            string? pattern = Patterns.Encode(Mapping.Current.Notes.Selected);
            if (pattern == null)
            {
                GuiWindowEditor.ShowInfo("SELECT NOTES TO SAVE AS A PATTERN");
                return;
            }

            name = Sanitize(name);
            if (name == "" || name == Empty)
                name = $"pattern {Directory.GetFiles(Folder, "*" + Extension).Length + 1}";

            try
            {
                File.WriteAllText(Path.Combine(Folder, name + Extension), pattern);
                Refresh(name);
                GuiWindowEditor.ShowInfo($"SAVED PATTERN '{name.ToUpper()}'");
            }
            catch (Exception ex)
            {
                Logging.Log($"Failed to save pattern '{name}'", LogSeverity.WARN, ex);
                GuiWindowEditor.ShowInfo("FAILED TO SAVE PATTERN");
            }
        }

        public static void PlaceSelected()
        {
            if (!HasSelection)
                return;

            string path = Path.Combine(Folder, Selection.Value.Current + Extension);

            if (!File.Exists(path))
            {
                Refresh();
                return;
            }

            Patterns.Place(File.ReadAllText(path).Trim());
        }

        public static void DeleteSelected()
        {
            if (!HasSelection)
                return;

            string name = Selection.Value.Current;

            try
            {
                File.Delete(Path.Combine(Folder, name + Extension));
                GuiWindowEditor.ShowInfo($"DELETED PATTERN '{name.ToUpper()}'");
            }
            catch (Exception ex)
            {
                Logging.Log($"Failed to delete pattern '{name}'", LogSeverity.WARN, ex);
            }

            Refresh();
        }
    }
}
