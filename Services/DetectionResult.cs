using LogLens.Services.Readers;

namespace LogLens.Services;

public record DetectionResult(ILogFormatReader Reader, IReadOnlyList<string> BufferedLines, StreamReader Remaining, float Score);
