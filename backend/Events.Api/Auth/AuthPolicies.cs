namespace Events.Api.Auth;

public static class AuthPolicies
{
    // Authorization policy name used on admin-only endpoints.
    public const string Admin = "Admin";

    // App role defined on the Entra ID app registration and assigned to admin users.
    public const string AdminRole = "Events.Admin";

    // Delegated scope the frontend requests when calling the API.
    public const string ManageScope = "Events.Manage";
}
