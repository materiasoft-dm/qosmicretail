namespace Mercurius.Shared.Admin
{
    public class RoleDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    public class RoleDetailDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public List<string> SelectedPages { get; set; } = new();
    }

    public class CreateRoleRequest
    {
        public string Name { get; set; } = string.Empty;
        public List<string> Pages { get; set; } = new();
    }

    public class UpdateRolePagesRequest
    {
        // Blank keeps the current name.
        public string? Name { get; set; }
        public List<string> Pages { get; set; } = new();
    }

    public class UserListItemDto
    {
        public string Id { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public string Roles { get; set; } = string.Empty;
        public List<string> RoleIds { get; set; } = new();
        public bool IsActive { get; set; }
        // Locked out after too many failed sign-ins (until LockoutEnd).
        public bool IsLockedOut { get; set; }
        public bool IsCurrentUser { get; set; }
        public string? PhotoUrl { get; set; }
        // Still has the password an administrator gave them; asked to choose their own at sign-in.
        public bool MustChangePassword { get; set; }
    }

    public class SetUserActiveRequest
    {
        public bool Activate { get; set; }
    }

    public class AssignUserRolesRequest
    {
        public List<string> RoleIds { get; set; } = new();
    }

    // The business half of its staff's business\username sign-in; null when none is set yet.
    public class BusinessSignInDto
    {
        public string? SignInName { get; set; }
    }

    // An admin adds a user to their own tenant and sets the first password.
    public class CreateUserRequest
    {
        // One or the other: with a Username they sign in as business\username and have no email.
        public string? Username { get; set; }
        public string Email { get; set; } = string.Empty;
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public List<string> RoleIds { get; set; } = new();
        // The password is a temporary one: they must choose their own the first time they sign in.
        public bool RequirePasswordChange { get; set; } = true;
    }

    // An admin sets a new password for a user who forgot theirs (also clears a lockout).
    public class ResetUserPasswordRequest
    {
        public string NewPassword { get; set; } = string.Empty;
        // They must choose their own password the next time they sign in.
        public bool RequirePasswordChange { get; set; } = true;
    }

    public class LogFileDto
    {
        public string FileName { get; set; } = string.Empty;
        public DateTime LastModified { get; set; }
        public long Size { get; set; }
    }

    public class LogLineDto
    {
        public string Text { get; set; } = string.Empty;
        public bool IsError { get; set; }
        public bool IsWarning { get; set; }
        public bool IsInfo { get; set; }
        public bool IsDebug { get; set; }
    }
}
