namespace Agentivity.Infrastructure.Workflow.Services.CredentialsManagement.OAuth;

/// <summary>
/// A provider a person signs in at to connect Agentivity to their account (OAuth 2.0, authorization code with PKCE). Its
/// addresses are fixed here, never taken from a connection, so a token is only ever sent to the provider that gave it.
/// </summary>
/// <param name="Id">How a connection kind names it (<see cref="Agentivity.Domain.Credentials.CredentialsTemplate.OAuthProvider"/>), and the
/// settings section of its app (<c>OAuth:&lt;Id&gt;:ClientId</c>, <c>ClientSecret</c>, <c>RedirectUri</c>).</param>
/// <param name="OfferedScopes">The only scopes a connection may ask for: what the steps of Agentivity use, nothing more.</param>
/// <param name="AccountScopes">Asked with every connection, to name the account it belongs to.</param>
/// <param name="UserInfoUrl">Where the address of the account is read, with the token just received.</param>
/// <param name="AuthorizeParameters">Added to the sign-in address (a renewal token, the consent asked again...).</param>
/// <param name="ClientInHeader">The app's ID and secret go in a Basic header when a token is asked (DocuSign), not in the form.</param>
public sealed record OAuthProvider(
    string Id,
    string DisplayName,
    string AuthorizeUrl,
    string TokenUrl,
    string? RevokeUrl,
    string UserInfoUrl,
    IReadOnlyList<string> OfferedScopes,
    IReadOnlyList<string> AccountScopes,
    IReadOnlyDictionary<string, string> AuthorizeParameters,
    bool ClientInHeader = false
);

/// <summary>The providers a connection can be made with by signing in.</summary>
public static class OAuthProviders
{
    public const string GoogleSheetsScope = "https://www.googleapis.com/auth/spreadsheets";
    public const string GoogleCalendarScope = "https://www.googleapis.com/auth/calendar.events";
    public const string GoogleDocsScope = "https://www.googleapis.com/auth/documents";

    /// <summary>Only the files the connection made or that were opened with Agentivity: the whole Drive is a restricted scope.</summary>
    public const string GoogleDriveFileScope = "https://www.googleapis.com/auth/drive.file";
    public const string GoogleSlidesScope = "https://www.googleapis.com/auth/presentations";
    public const string GoogleFormsScope = "https://www.googleapis.com/auth/forms.body";
    public const string GoogleFormsResponsesScope = "https://www.googleapis.com/auth/forms.responses.readonly";
    public const string GoogleContactsScope = "https://www.googleapis.com/auth/contacts";
    public const string GoogleTasksScope = "https://www.googleapis.com/auth/tasks";

    /// <summary>
    /// Google: Sheets, Calendar, Docs, Drive (its files only), Slides, Forms, Contacts and Tasks, all declared before Google's review
    /// (founder, 2026-11-11): a scope added after it means a new review. No restricted scope: no Gmail (founder, 2026-11-09) and no
    /// whole Drive, which would need a paid security assessment every year.
    /// </summary>
    public static OAuthProvider Google { get; } =
        new(
            Id: "google",
            DisplayName: "Google",
            AuthorizeUrl: "https://accounts.google.com/o/oauth2/v2/auth",
            TokenUrl: "https://oauth2.googleapis.com/token",
            RevokeUrl: "https://oauth2.googleapis.com/revoke",
            UserInfoUrl: "https://openidconnect.googleapis.com/v1/userinfo",
            OfferedScopes: [GoogleSheetsScope, GoogleCalendarScope, GoogleDocsScope, GoogleDriveFileScope, GoogleSlidesScope, GoogleFormsScope, GoogleFormsResponsesScope, GoogleContactsScope, GoogleTasksScope],
            AccountScopes: ["openid", "email"],
            // A renewal token is only given with offline access, and only again when the consent is asked again.
            AuthorizeParameters: new Dictionary<string, string> { ["access_type"] = "offline", ["prompt"] = "consent", ["include_granted_scopes"] = "true" }
        );

    /// <summary>
    /// Dropbox: its files and folders, read and written, and their shared links. Dropbox has no grant without signing in: the app is
    /// Agentivity's when the deployment has one, or the person's own, made in Dropbox's App Console. A renewal token is given only
    /// with offline access, and it lasts until it is taken back.
    /// </summary>
    public static OAuthProvider Dropbox { get; } =
        new(
            Id: "dropbox",
            DisplayName: "Dropbox",
            AuthorizeUrl: "https://www.dropbox.com/oauth2/authorize",
            TokenUrl: "https://api.dropboxapi.com/oauth2/token",
            // Dropbox takes a token back by a call made with it, not by a form: the person removes the app from their account.
            RevokeUrl: null,
            UserInfoUrl: "https://api.dropboxapi.com/2/openid/userinfo",
            OfferedScopes: ["files.metadata.read", "files.content.read", "files.content.write", "sharing.write"],
            AccountScopes: ["account_info.read"],
            AuthorizeParameters: new Dictionary<string, string> { ["token_access_type"] = "offline" }
        );

    /// <summary>
    /// DocuSign: its envelopes, sent, read and voided, and its templates. The app is Agentivity's when the deployment has one, or the
    /// person's own (an integration key made in DocuSign's Apps and Keys). DocuSign takes the app's ID and secret in a Basic header; its
    /// renewal token lasts about thirty days, renewed with each use (extended). A token is taken back by the person only (Connected Apps).
    /// </summary>
    public static OAuthProvider DocuSign { get; } =
        new(
            Id: "docusign",
            DisplayName: "DocuSign",
            AuthorizeUrl: "https://account.docusign.com/oauth/auth",
            TokenUrl: "https://account.docusign.com/oauth/token",
            RevokeUrl: null,
            UserInfoUrl: "https://account.docusign.com/oauth/userinfo",
            OfferedScopes: ["signature"],
            AccountScopes: ["signature", "extended"],
            AuthorizeParameters: new Dictionary<string, string>(),
            ClientInHeader: true
        );

    public static IReadOnlyList<OAuthProvider> All { get; } = [Google, Dropbox, DocuSign];

    public static OAuthProvider? ById(string? id) => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}
