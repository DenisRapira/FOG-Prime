namespace FOG.Agent;

public sealed record CompatibilityBlock(bool IsActive, string? Signal, string? Reason)
{
	public static CompatibilityBlock None { get; } = new CompatibilityBlock(IsActive: false, null, null);
}
