namespace Techno.Paper.Api.Services;

/// <summary>A shared Windows ERP user and the portal operations available on that profile.</summary>
public sealed record ManagedUser(string Username, string? Code, string? Description, bool Administrator, bool Protected,
    string[] Sites, string Version, bool Archived, string[] LinkedUsers);

/// <summary>A valid site in the current company's configured transaction database.</summary>
public sealed record ManagedSite(string Code, string Name);

/// <summary>A bounded user search and available actions for the current utility screen.</summary>
public sealed record ManagedUsersResponse(ManagedUser[] Users, ManagedSite[] Sites, bool CanEdit, bool CanCreate,
    bool CanReset, bool CanDelete, bool HasMore, bool CanEditPermissions);

/// <summary>Confirms account removal against the profile version shown to the administrator.</summary>
public sealed record DeleteManagedUserRequest(string Version);

/// <summary>A new non-administrator ERP account with explicit initial credentials and site access.</summary>
public sealed record CreateManagedUserRequest(string Username, string Description, string Password, string[] Sites);

/// <summary>Replaces a user's description and selected-company site assignments.</summary>
public sealed record UpdateManagedUserRequest(string Description, string[] Sites, string Version);

/// <summary>Sets an explicit replacement password; never resets it to the login name.</summary>
public sealed record ResetManagedPasswordRequest(string Password);

/// <summary>A menu catalog row and the user's selected-company or global grant.</summary>
public sealed record ManagedGrant(string Module, string Name, string Label, string Parent, string Placement,
    bool? Active, string? Rights, bool Locked, string Version);

/// <summary>Sets or removes one company-specific menu grant using an optimistic version.</summary>
public sealed record UpdateManagedGrantRequest(string Module, string Name, bool? Active, bool Add, bool Edit, bool Delete,
    bool Print, string Version);
