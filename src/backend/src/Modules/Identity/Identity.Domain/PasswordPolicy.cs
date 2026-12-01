using Laundry.BuildingBlocks.Domain;

namespace Laundry.Identity.Domain;

public static class PasswordPolicy
{
    // Lengths are counted in UTF-16 characters (string.Length).
    public const int MinLength = 10;
    public const int MaxLength = 128;

    public static Result Validate(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinLength)
        {
            return Result.Failure(Error.Validation(
                "password-too-short",
                $"The password must have at least {MinLength} characters."));
        }

        if (password.Length > MaxLength)
        {
            return Result.Failure(Error.Validation(
                "password-too-long",
                $"The password must have at most {MaxLength} characters."));
        }

        return Result.Success();
    }
}
