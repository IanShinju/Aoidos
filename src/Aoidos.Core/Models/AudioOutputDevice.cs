namespace Aoidos.Core.Models;

/// <summary>A place the sound can come out of, such as speakers, headphones or a TV.</summary>
public sealed record AudioOutputDevice(string Id, string Name, bool IsDefault);
