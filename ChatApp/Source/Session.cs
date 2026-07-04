namespace ChatApp.Source
{
    /// <summary>
    /// Aktuálne prihlásený používateľ (platí len počas behu aplikácie).
    /// </summary>
    public static class Session
    {
        public static User? CurrentUser { get; private set; }

        public static bool IsLoggedIn => CurrentUser is not null;

        public static void SignIn(User user) => CurrentUser = user;

        public static void SignOut() => CurrentUser = null;
    }
}
