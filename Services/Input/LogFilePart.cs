namespace LogLens.Services.Input;

// One log inside an upload: the file itself, the content of a .gz, or one file in a .zip
public record LogFilePart(string Name, Stream Stream);
