namespace Subcore.Core;

/// <summary>A problem the user can act on. Front ends show the message without a stack trace.</summary>
public class SubcoreException(string message) : Exception(message);
