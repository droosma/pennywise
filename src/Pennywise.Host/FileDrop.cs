namespace Pennywise.Host;

public sealed record FileDrop(string Name, string Accept, string Help, bool Multiple = false);
