using Laundry.BuildingBlocks.Domain;

namespace Laundry.Identity.Domain;

public sealed record Email
{
    public const int MaxLength = 254;
    public const int MaxLocalPartLength = 64;
    public const int MaxLabelLength = 63;

    private const string ForbiddenCharacters = "<>()[],;:\\\"";

    private Email(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<Email> Create(string? input)
    {
        var value = input?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(value))
            {
                return Invalid("The email address must not be empty.");
            }

        if (value.Length > MaxLength)
        {
            return Invalid($"The email address must not be longer than {MaxLength} characters.");
        }

        if (value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || ForbiddenCharacters.Contains(c)))
        {
            return Invalid("The email address contains a character that is not allowed.");
        }

        var parts = value.Split('@');
        if (parts.Length != 2)
        {
            return Invalid("The email address must contain exactly one @ sign.");
        }

        var (local, domain) = (parts[0], parts[1]);
        if (local.Length == 0 || local.Length > MaxLocalPartLength)
        {
            return Invalid($"The part before the @ sign must have 1 to {MaxLocalPartLength} characters.");
        }

        if (!domain.Contains('.'))
        {
            return Invalid("The domain of the email address must contain a dot.");
        }

        var labels = domain.Split('.');
        if (labels.Any(label => label.Length == 0))
        {
            return Invalid("The domain of the email address must not start or end with a dot or contain an empty part.");
        }

        if (labels.Any(label => label.Length > MaxLabelLength))
        {
            return Invalid($"Each part of the domain must not be longer than {MaxLabelLength} characters.");
        }

        return new Email(value);
    }

    public override string ToString() => Value;

    private static Error Invalid(string description) => Error.Validation("email-invalid", description);
}
