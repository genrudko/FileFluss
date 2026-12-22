namespace FileFluss.Core.Updates;
/// <summary>A package or release manifest failed a required trust check.</summary>
public sealed class UpdateVerificationException(string message) : Exception(message);
