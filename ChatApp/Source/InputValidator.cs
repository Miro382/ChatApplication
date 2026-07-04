using System.Text.RegularExpressions;

namespace ChatApp.Source
{
    public static class InputValidator
    {
        public const int MinPasswordLength = 8;

        private static readonly Regex EmailRegex = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);

        public static bool IsValidEmail(string email) => EmailRegex.IsMatch(email);
    }
}
