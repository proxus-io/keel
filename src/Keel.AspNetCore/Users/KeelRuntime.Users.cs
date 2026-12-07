namespace Keel.AspNetCore;

public sealed partial class KeelRuntime
{
    private Users.UserDirectory? _users;

    /// <summary>Is the user directory in use (<c>Keel:Users:Enabled</c> and a PostgreSQL connection string)?</summary>
    public bool UsersActive => Options.Users.Enabled && Options.PostgresConnectionString is not null;

    /// <summary>The per-request user directory gate (<see cref="Users.UserDirectory"/>), created on first use.</summary>
    public Users.UserDirectory Users => LazyInitializer.EnsureInitialized(ref _users, () => new Users.UserDirectory(this));
}
