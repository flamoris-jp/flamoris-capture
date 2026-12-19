namespace Flamoris.Capture.Core;

// Coordinates are target client pixels, never virtual-desktop coordinates.
public sealed record ControlCommand(string Action, int? X = null, int? Y = null,
    int? EndX = null, int? EndY = null, int? Steps = null, string? Text = null, string? Key = null,
    int? StartMs = null, int? DurationMs = null)
{
    public static readonly string[] Actions = ["click", "drag", "scroll", "text", "key", "recordStart", "recordStop", "save"];
    public void Validate()
    {
        bool point = Action is "click" or "drag" or "scroll";
        bool drag = Action == "drag";
        static bool Coordinate(int? n, bool required) => required ? n is >= 0 and < 32768 : n is null;
        bool excerpt = Action == "save" && (StartMs.HasValue || DurationMs.HasValue);
        if ((excerpt ? StartMs is null or < 0 or > 900000 || DurationMs is null or < 1 or > 30000
                     : StartMs.HasValue || DurationMs.HasValue) || !Actions.Contains(Action) || !Coordinate(X, point) || !Coordinate(Y, point) ||
            !Coordinate(EndX, drag) || !Coordinate(EndY, drag) ||
            (Action == "scroll" ? Steps is null or 0 or < -5 or > 5 : Steps != null) ||
            (Action == "text" ? string.IsNullOrEmpty(Text) || Text.Length > 256 || Text.Any(char.IsControl) : Text != null) ||
            (Action == "key" ? Key is not ("Left" or "Right" or "Up" or "Down" or "Space" or "Home" or "End" or "Escape" or "Enter" or "Tab") : Key != null))
            throw new CaptureFault("invalid_request");
    }
}
