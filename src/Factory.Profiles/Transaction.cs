namespace Factory.Profiles;

/// <summary>
/// One transaction, in the bank-neutral shape every profile produces.
/// </summary>
/// <param name="Date">The booking date.</param>
/// <param name="Amount">Positive is money in, negative is money out.</param>
/// <param name="Description">The purpose, details or payee, trimmed.</param>
public sealed record Transaction(DateOnly Date, decimal Amount, string Description);

/// <summary>
/// What applying a profile to a file gives: the transactions, or the reason the file was refused.
/// </summary>
/// <param name="Transactions">The transactions, in file order, when the file was read.</param>
/// <param name="Rejection">Why the file was refused, when it was.</param>
public sealed record ImportResult(IReadOnlyList<Transaction>? Transactions, string? Rejection)
{
    /// <summary>
    /// True when the file was refused.
    /// </summary>
    public bool Rejected => Rejection is not null;

    /// <summary>
    /// A file that was read.
    /// </summary>
    public static ImportResult Read(IReadOnlyList<Transaction> transactions) => new(transactions, null);

    /// <summary>
    /// A file that was refused.
    /// </summary>
    public static ImportResult Refused(string reason) => new(null, reason);
}
