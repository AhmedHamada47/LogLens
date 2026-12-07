namespace LogLens.Services.Learning;

// One piece of an entry's first line. Start/End are positions in the original line.
public record LinePart(string Slot, PartKind Kind, int Start, int End, string Text, string Value, string? Key);
