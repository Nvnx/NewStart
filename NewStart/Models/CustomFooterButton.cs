using System.Text.Json.Serialization;

namespace NewStart.Models
{
    /// <summary>
    /// A footer button the user made: anything Windows can open — a program, a file, a folder, a
    /// web address — under a name of their choosing. Sits in the footer's list beside the built-in
    /// places, by <see cref="Key"/>, and is shown, hidden and reordered the same way they are.
    /// </summary>
    public sealed class CustomFooterButton
    {
        public const string KeyPrefix = "custom:";

        /// <summary>Stable across renames, so the footer's order keeps finding it.</summary>
        public string Id     { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Label  { get; set; } = string.Empty;

        /// <summary>What it opens. Environment variables are expanded when it is clicked.</summary>
        public string Target { get; set; } = string.Empty;

        [JsonIgnore] public string Key => KeyPrefix + Id;

        [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Label) ? Target : Label;
    }
}
