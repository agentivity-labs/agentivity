using Agentivity.Domain.Credentials;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement.OAuth;

namespace Agentivity.Infrastructure.Workflow.Catalog.Metadata;

/// <summary>
/// Registers all credential templates used by workflow nodes.
/// Call RegisterAll() during application startup.
/// </summary>
public static class OrchestrationCredentialsTemplates
{
    /// <summary>
    /// Registers all credential templates.
    /// </summary>
    public static void RegisterAll()
    {
        RegisterOpenAiTemplate();
        RegisterAnthropicTemplate();
        RegisterDeepSeekTemplate();
        RegisterOpenRouterTemplate();
        RegisterXAiTemplate();
        RegisterGeminiTemplate();
        RegisterSmtpTemplate();
        RegisterImapTemplate();
        RegisterHttpApiTemplate();
        RegisterSlackTemplate();
        RegisterHubSpotTemplate();
        RegisterNotionTemplate();
        RegisterTavilyTemplate();
        RegisterSerpApiTemplate();
        RegisterSearXngTemplate();
        RegisterFirecrawlTemplate();
        RegisterWordPressTemplate();
        RegisterOpenAiImageTemplate();
        RegisterRecraftTemplate();
        RegisterSupabaseTemplate();
        RegisterQdrantTemplate();
        RegisterPineconeTemplate();
        RegisterAwsBedrockTemplate();
        RegisterCohereTemplate();
        RegisterGoogleTemplate();
        RegisterTelegramTemplate();
        RegisterDiscordTemplate();
        RegisterAirtableTemplate();
        RegisterStripeTemplate();
        RegisterBrevoTemplate();
        RegisterResendTemplate();
        RegisterMailerLiteTemplate();
        RegisterMailchimpTemplate();
        RegisterGitHubTemplate();
        RegisterLinearTemplate();
        RegisterTrelloTemplate();
        RegisterJiraTemplate();
        RegisterPipedriveTemplate();
        RegisterTypeformTemplate();
        RegisterTallyTemplate();
        RegisterCalendlyTemplate();
        RegisterCalComTemplate();
        RegisterAsanaTemplate();
        RegisterClickUpTemplate();
        RegisterTodoistTemplate();
        RegisterAttioTemplate();
        RegisterZendeskTemplate();
        RegisterFreshdeskTemplate();
        RegisterIntercomTemplate();
        RegisterMondayTemplate();
        RegisterShopifyTemplate();
        RegisterWooCommerceTemplate();
        RegisterKlaviyoTemplate();
        RegisterActiveCampaignTemplate();
        RegisterWebflowTemplate();
        RegisterContentfulTemplate();
        RegisterTwilioTemplate();
        RegisterWhatsAppTemplate();
        RegisterSendGridTemplate();
        RegisterPostmarkTemplate();
        RegisterMailgunTemplate();
        RegisterMollieTemplate();
        RegisterPayPalTemplate();
        RegisterPennylaneTemplate();
        RegisterQontoTemplate();
        RegisterZoomTemplate();
        RegisterDropboxTemplate();
        RegisterBoxTemplate();
        RegisterMiroTemplate();
        RegisterZohoCrmTemplate();
        RegisterCloseTemplate();
        RegisterCopperTemplate();
        RegisterFolkTemplate();
        RegisterLemlistTemplate();
        RegisterLuccaTemplate();
        RegisterBambooHrTemplate();
        RegisterPersonioTemplate();
        RegisterGreenhouseTemplate();
        RegisterWorkableTemplate();
        RegisterGitLabTemplate();
        RegisterSentryTemplate();
        RegisterVercelTemplate();
        RegisterPagerDutyTemplate();
        RegisterBitbucketTemplate();
        RegisterHelpScoutTemplate();
        RegisterCrispTemplate();
        RegisterGorgiasTemplate();
        RegisterFrontTemplate();
        RegisterLiveChatTemplate();
        RegisterYousignTemplate();
        RegisterDocuSignTemplate();
        RegisterPandaDocTemplate();
        RegisterSellsyTemplate();
        RegisterAxonautTemplate();
        RegisterBaserowTemplate();
        RegisterNocoDbTemplate();
        RegisterCodaTemplate();
        RegisterSmartSuiteTemplate();
        RegisterPostHogTemplate();
        RegisterMixpanelTemplate();
        RegisterPlausibleTemplate();
        RegisterAmplitudeTemplate();
        RegisterUmamiTemplate();
        RegisterAcuityTemplate();
        RegisterSimplyBookTemplate();
        RegisterSetmoreTemplate();
        RegisterYouCanBookMeTemplate();
        RegisterZohoBookingsTemplate();
        RegisterPrestaShopTemplate();
        RegisterBigCommerceTemplate();
        RegisterPolarTemplate();
        RegisterPaddleTemplate();
        RegisterGumroadTemplate();
        RegisterBlueskyTemplate();
        RegisterMastodonTemplate();
        RegisterLinkedInTemplate();
        RegisterYouTubeTemplate();
        RegisterGhostTemplate();
        RegisterFacebookPagesTemplate();
        RegisterInstagramTemplate();
        RegisterThreadsTemplate();
    }

    private static void RegisterTokenTemplate(string id, string displayName, string description, int icon, string iconColor, string guide, string label, string helpText) =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = id,
                Category = CredentialsCategories.Other,
                DisplayName = displayName,
                Description = description,
                Icon = icon,
                IconColor = iconColor,
                TestedOnSave = true,
                Guide = guide,
                Fields =
                [
                    new()
                    {
                        Key = "token",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = label,
                        HelpText = helpText,
                    },
                ],
            }
        );

    private static void RegisterResendTemplate() =>
        RegisterTokenTemplate(
            "resend",
            "Resend",
            "A Resend API key, for the Resend step.",
            0xe462,
            "#FF000000",
            """
            ## Connect Resend
            1. Open https://resend.com/api-keys and press **Create API key**.
            2. Give it **Full access** to manage contacts too, or **Sending access** to send emails only.
            3. Copy the key (it starts with `re_`) and paste it here. Resend shows it only once.

            Emails go out from an address of a domain checked in Resend: **Domains**, then **Add domain**.
            """,
            "API key",
            "From Resend: API Keys. It starts with re_."
        );

    private static void RegisterMailerLiteTemplate() =>
        RegisterTokenTemplate(
            "mailerlite",
            "MailerLite",
            "A MailerLite API token, for the MailerLite step.",
            0xe138,
            "#FF09C269",
            """
            ## Connect MailerLite
            1. In MailerLite, open **Integrations**, then **MailerLite API**, then **Use**.
            2. Press **Generate new token**, give it a name, and copy the token. Paste it here.

            MailerLite accepts 120 calls a minute: a step that goes through many subscribers waits when it needs to.
            """,
            "API token",
            "From MailerLite: Integrations, MailerLite API."
        );

    private static void RegisterMailchimpTemplate() =>
        RegisterTokenTemplate(
            "mailchimp",
            "Mailchimp",
            "A Mailchimp API key, for the Mailchimp step.",
            0xe3cf,
            "#FFFFE01B",
            """
            ## Connect Mailchimp
            1. In Mailchimp, open your profile (top right), then **Profile**, **Extras**, **API keys**.
            2. Press **Create A Key**, give it a name, and copy the key. Paste it here.

            The key acts for the person who made it, and does not expire: delete it in Mailchimp to take the access back.
            """,
            "API key",
            "From Mailchimp: Profile, Extras, API keys."
        );

    private static void RegisterGitHubTemplate() =>
        RegisterTokenTemplate(
            "github",
            "GitHub",
            "A GitHub fine-grained personal access token, for the GitHub step and triggers.",
            0xe176,
            "#FF24292F",
            """
            ## Connect GitHub
            1. Open https://github.com/settings/personal-access-tokens/new.
            2. Choose its **expiration**, the **resource owner**, and the **repositories** the workflows may use.
            3. Under **Permissions**, **Repository permissions**, give **Issues**: Read and write, and **Pull requests**: Read-only. For the triggers, add **Webhooks**: Read and write.
            4. Press **Generate token**, copy it (it starts with `github_pat_`) and paste it here. GitHub shows it only once.

            When the token expires, make a new one and paste it in this connection.
            """,
            "Personal access token",
            "From GitHub: Settings, Developer settings, Fine-grained tokens."
        );

    private static void RegisterLinearTemplate() =>
        RegisterTokenTemplate(
            "linear",
            "Linear",
            "A Linear personal API key, for the Linear step.",
            0xf059c,
            "#FF5E6AD2",
            """
            ## Connect Linear
            1. In Linear, open **Settings**, then **Account**, then **Security & access**.
            2. Under **Personal API keys**, press **New key**, give it a name, and copy the key (it starts with `lin_api_`). Paste it here.

            The key acts for you, with your access to the teams.
            Linear's triggers need the key of a workspace admin: only an admin can make a webhook.
            """,
            "Personal API key",
            "From Linear: Settings, Account, Security & access."
        );

    private static void RegisterTrelloTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "trello",
                Category = CredentialsCategories.Other,
                DisplayName = "Trello",
                Description = "A Trello API key and token, for the Trello step.",
                Icon = 0xe1b1,
                IconColor = "#FF0079BF",
                TestedOnSave = true,
                Guide = """
                    ## Connect Trello
                    1. Open https://trello.com/power-ups/admin and press **New** to make a Power-Up for your workspace (its name and email are enough).
                    2. Open it, then **API key**, and press **Generate a new API key**. Copy the key and paste it below.
                    3. On the same page, follow the **Token** link, allow the access, and copy the token. Paste it below.

                    The token acts for you, on the boards you can open.
                    """,
                Fields =
                [
                    new() { Key = "api_key", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From your Power-Up's API key page." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Token", HelpText = "From the Token link on the same page." },
                ],
            }
        );

    private static void RegisterJiraTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "jira",
                Category = CredentialsCategories.Other,
                DisplayName = "Jira",
                Description = "A Jira Cloud site, an email address and an API token, for the Jira step.",
                Icon = 0xe256,
                IconColor = "#FF0052CC",
                TestedOnSave = true,
                Guide = """
                    ## Connect Jira
                    1. Open https://id.atlassian.com/manage-profile/security/api-tokens and press **Create API token**.
                    2. Give it a name and an expiry (one year at most), then copy the token. Paste it below.
                    3. Give your Jira site (acme for acme.atlassian.net) and the email address of your Atlassian account.

                    The token acts for you, with your access to the projects. When it expires, make a new one and paste it here.
                    """,
                Fields =
                [
                    new() { Key = "site", Type = CredentialsFieldType.Text, Required = true, Label = "Site", Placeholder = "acme", HelpText = "Your Jira site: acme for acme.atlassian.net." },
                    new() { Key = "email", Type = CredentialsFieldType.Text, Required = true, Label = "Email address", HelpText = "The email address of your Atlassian account." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API token", HelpText = "From id.atlassian.com: Security, API tokens." },
                ],
            }
        );

    private static void RegisterPipedriveTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "pipedrive",
                Category = CredentialsCategories.Other,
                DisplayName = "Pipedrive",
                Description = "A Pipedrive company domain and API token, for the Pipedrive step.",
                Icon = 0xf06be,
                IconColor = "#FF1A1A1A",
                TestedOnSave = true,
                Guide = """
                    ## Connect Pipedrive
                    1. In Pipedrive, open your profile (top right), then **Personal preferences**, then **API**.
                    2. Copy **Your personal API token** and paste it below.
                    3. Give your company domain: acme for acme.pipedrive.com, as in your browser's address.

                    The token acts for you, with your access in Pipedrive.
                    """,
                Fields =
                [
                    new() { Key = "company_domain", Type = CredentialsFieldType.Text, Required = true, Label = "Company domain", Placeholder = "acme", HelpText = "acme for acme.pipedrive.com." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API token", HelpText = "From Pipedrive: Personal preferences, API." },
                ],
            }
        );

    private static void RegisterTelegramTemplate() =>
        RegisterTokenTemplate(
            "telegram",
            "Telegram",
            "A Telegram bot's token, for the Telegram step.",
            0xe571,
            "#FF26A5E4",
            """
            ## Connect Telegram
            In two minutes, from the Telegram app.

            1. In Telegram, open a chat with **@BotFather** (the official one, with a blue check mark).
            2. Send `/newbot`, then give the bot a name and a username that ends in `bot`.
            3. BotFather answers with a token such as `123456789:AA…`. Copy it and paste it here.

            Then, before the bot can write to someone:
            - **A person:** they open the bot in Telegram and press **Start** once.
            - **A group:** add the bot to the group.
            - **A channel:** add the bot as an administrator allowed to post.

            To find a chat's ID, send a message in that chat (or to the bot), then open
            `https://api.telegram.org/bot<token>/getUpdates` in a browser: the ID is under `chat`, `id`. A public channel can also be given as `@its_name`.
            """,
            "Bot token",
            "From @BotFather in Telegram, after /newbot."
        );

    private static void RegisterDiscordTemplate() =>
        RegisterTokenTemplate(
            "discord",
            "Discord",
            "A Discord bot's token, for the Discord step.",
            0xe2c3,
            "#FF5865F2",
            """
            ## Connect Discord
            In five minutes. You need the **Manage Server** permission on the server.

            1. Open the Discord Developer Portal: https://discord.com/developers/applications and press **New Application**.
            2. Open **Bot**, then **Reset Token**, and copy the token. Paste it here.
            3. To read messages, turn on **Message Content Intent** on the same page.
            4. Open **OAuth2**, then **URL Generator**: tick `bot`, then the permissions **View Channels**, **Send Messages**,
               **Read Message History** and **Add Reactions** (**Manage Messages** to delete other people's messages).
            5. Open the address it gives, choose the server and press **Authorize**.

            To get a channel's ID in Discord: **User Settings**, **Advanced**, turn on **Developer Mode**, then right-click the
            channel and choose **Copy Channel ID**. In the step, choosing the server lists its channels.
            """,
            "Bot token",
            "From the Developer Portal: your application, Bot, Reset Token."
        );

    private static void RegisterAirtableTemplate() =>
        RegisterTokenTemplate(
            "airtable",
            "Airtable",
            "An Airtable personal access token, for the Airtable step.",
            0xe2e9,
            "#FFFCB400",
            """
            ## Connect Airtable
            In two minutes.

            1. Open https://airtable.com/create/tokens and press **Create token**.
            2. Give it these scopes:
               - `data.records:read` and `data.records:write`
               - `schema.bases:read`, to choose bases and tables from a list
               - `webhook:manage`, for the triggers (it needs creator access to the base)
               - `user.email:read`, optional, to show which account is connected
            3. Under **Access**, add the bases the workflows may use, or all of them.
            4. Press **Create token**, copy it (it starts with `pat`) and paste it here. Airtable shows it only once.

            Airtable accepts five calls a second per base: a step that writes many records waits when it needs to.
            """,
            "Personal access token",
            "From airtable.com/create/tokens; it starts with pat."
        );

    private static void RegisterStripeTemplate() =>
        RegisterTokenTemplate(
            "stripe",
            "Stripe",
            "A Stripe secret or restricted key, for the Stripe step.",
            0xe19f,
            "#FF635BFF",
            """
            ## Connect Stripe
            Start with a **test** key: workflows run on test data, and no money moves.

            1. Open https://dashboard.stripe.com/test/apikeys (the **Developers** page, **API keys**, in test mode).
            2. **Recommended:** press **Create restricted key** and allow only what the workflows need, for example
               **Customers**: Write, **PaymentIntents**: Read, **Invoices**: Read, **Payment Links**: Write, **Prices**: Read,
               **Balance**: Read. The key starts with `rk_test_`.
            3. Or copy the **Secret key**, which starts with `sk_test_` and can do everything.
            4. Paste it here. The connection test says whether the key is in test or live mode.

            When the workflows are ready, make a live key the same way (it starts with `rk_live_` or `sk_live_`) in a new connection.
            """,
            "Secret or restricted key",
            "From Stripe: Developers, API keys. A test key starts with sk_test_ or rk_test_."
        );

    private static void RegisterBrevoTemplate() =>
        RegisterTokenTemplate(
            "brevo",
            "Brevo",
            "A Brevo API key, for the Brevo step.",
            0xe3c3,
            "#FF0B996E",
            """
            ## Connect Brevo
            Works with Brevo's free plan; it takes two minutes.

            1. Open https://app.brevo.com/settings/keys/api (your name, top right, then **SMTP & API**, then **API Keys**).
            2. Press **Generate a new API key**, give it a name, and copy the key (it starts with `xkeysib-`). Paste it here.
            3. To send emails, the sender's address must be verified in Brevo: **Senders, Domains & Dedicated IPs**, then **Senders**.

            Brevo may limit sending from a new account until it has reviewed the account.
            """,
            "API key",
            "From Brevo: SMTP & API, API Keys. It starts with xkeysib-."
        );

    // Made by signing in at Google: the server fills the tokens. Only the client of an app of one's own is typed, for an
    // installation without Agentivity's Google app (a self-hosted one).
    private static void RegisterGoogleTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "google",
                Category = CredentialsCategories.Other,
                DisplayName = "Google",
                Description = "A Google account, for the Google Sheets, Calendar, Docs, Drive, Slides, Forms, Contacts and Tasks steps. You connect it by signing in with Google.",
                Icon = 0xe043,
                IconColor = "#FF4285F4",
                OAuthProvider = OAuthProviders.Google.Id,
                Guide = """
                    ## Connect Google
                    Click **Connect with Google**, choose the account and allow what Agentivity asks: Google Sheets, Calendar, Docs, Drive, Slides, Forms, Contacts and Tasks. For Drive, Agentivity sees only the files it creates or that you open with it, never the rest of your Drive. Agentivity never sees your password, and you can remove its access at any time at https://myaccount.google.com/permissions.

                    ## On an installation of your own
                    If this installation has no Agentivity Google app, use one of your own: in https://console.cloud.google.com/auth/clients make a **Web application** client, add this instance's address followed by `/api/v1/oauth/callback` to its **Authorized redirect URIs**, turn on the APIs of the services you use (Google Sheets, Calendar, Docs, Drive, Slides, Forms, People for Contacts, Tasks), then give its client ID and client secret here.
                    """,
                Fields =
                [
                    new() { Key = OAuthFields.ClientId, Type = CredentialsFieldType.Text, Required = false, Label = "Client ID (your own Google app)", HelpText = "Only if this installation has no Agentivity Google app." },
                    new() { Key = OAuthFields.ClientSecret, Type = CredentialsFieldType.Secret, Required = false, Label = "Client secret (your own Google app)" },
                    new() { Key = OAuthFields.AccessToken, Type = CredentialsFieldType.Secret, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.RefreshToken, Type = CredentialsFieldType.Secret, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.ExpiresAt, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.Scopes, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.Account, Required = false, SetByServer = true, Label = "Account" },
                    new() { Key = OAuthFields.Status, Required = false, SetByServer = true },
                ],
            }
        );
    }

    private static void RegisterCohereTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "cohere",
                Category = CredentialsCategories.AiModels,
                DisplayName = "Cohere",
                Description = "Credentials for Cohere's API (rerank, embeddings, Command R+ chat).",
                Icon = 0xec35, // smart_toy
                IconColor = "#FF39594D", // Cohere dark green
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = false,
                        Label = "Base URL",
                        Placeholder = "https://api.cohere.com/v2",
                        HelpText = "Leave empty to use Cohere's default API endpoint.",
                    },
                ],
            }
        );
    }

    private static void RegisterAwsBedrockTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "aws_bedrock",
                Category = CredentialsCategories.AiModels,
                DisplayName = "AWS Bedrock",
                Description = "AWS credentials used to sign Bedrock InvokeModel requests (SigV4). Used by the AWS Bedrock LLM model node.",
                Icon = 0xec35, // smart_toy
                IconColor = "#FFFF9900", // AWS orange
                Fields =
                [
                    new()
                    {
                        Key = "access_key_id",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "Access Key ID",
                        Placeholder = "AKIA...",
                    },
                    new()
                    {
                        Key = "secret_access_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "Secret Access Key",
                    },
                    new()
                    {
                        Key = "region",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Region",
                        Placeholder = "us-east-1",
                        HelpText = "The AWS region where Bedrock model access is enabled for this account.",
                    },
                    new()
                    {
                        Key = "model",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Model",
                        HelpText = "The Bedrock model ID, exactly as the AWS console shows it under Model access (Bedrock gives no list to choose from). A step can still choose another one.",
                    },
                ],
            }
        );
    }

    private static void RegisterPineconeTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "pinecone",
                Category = CredentialsCategories.Data,
                DisplayName = "Pinecone",
                Description = "Connection settings for a Pinecone index. Used by Pinecone Vector Store.",
                Icon = 0xe1db, // storage
                IconColor = "#FF1A1A2E", // Pinecone dark navy
                Fields =
                [
                    new()
                    {
                        Key = "host",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Index host",
                        Placeholder = "my-index-abc123.svc.us-east-1-aws.pinecone.io",
                        HelpText = "The index's own host, from the Pinecone console (Database > your index > Host). Not the generic api.pinecone.io endpoint.",
                    },
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "pcsk_...",
                    },
                ],
            }
        );
    }

    private static void RegisterQdrantTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "qdrant",
                Category = CredentialsCategories.Data,
                DisplayName = "Qdrant",
                Description = "Connection settings for a Qdrant vector database instance (self-hosted or Qdrant Cloud). Used by Qdrant Vector Store.",
                Icon = 0xe1db, // storage
                IconColor = "#FFDC244C", // Qdrant red
                Fields =
                [
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Base URL",
                        Placeholder = "http://localhost:6333",
                        HelpText = "Qdrant REST API base URL (self-hosted) or cluster URL (Qdrant Cloud).",
                    },
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = false,
                        Label = "API Key",
                        HelpText = "Required for Qdrant Cloud. Leave empty for a local instance with no auth.",
                    },
                ],
            }
        );
    }

    private static void RegisterFirecrawlTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "firecrawl",
                Category = CredentialsCategories.Web,
                DisplayName = "Firecrawl",
                Description = "Credentials for Firecrawl web scraping. Used by Firecrawl scraper nodes and AI scraper tools.",
                Icon = 0xe894,
                IconColor = "#FFEF6C00",
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "fc-...",
                    },
                ],
            }
        );
    }

    private static void RegisterTavilyTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "tavily",
                Category = CredentialsCategories.Web,
                DisplayName = "Tavily",
                Description = "Credentials for Tavily web search. Used by Tavily web search nodes and AI search tools.",
                Icon = 0xe8b6,
                IconColor = "#FF4CAF50",
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "tvly-...",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = false,
                        Label = "Base URL",
                        DefaultValue = "https://api.tavily.com/search",
                    },
                ],
            }
        );
    }

    private static void RegisterSerpApiTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "serpapi",
                Category = CredentialsCategories.Web,
                DisplayName = "SerpApi",
                Description = "Credentials for SerpApi web search. Used by SerpApi web search nodes and AI search tools.",
                Icon = 0xe8b6,
                IconColor = "#FFFF9800",
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = false,
                        Label = "Base URL",
                        DefaultValue = "https://serpapi.com/search.json",
                    },
                ],
            }
        );
    }

    private static void RegisterSearXngTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "searxng",
                Category = CredentialsCategories.Web,
                DisplayName = "SearXNG",
                Description = "Connection settings for a SearXNG instance. Used by SearXNG web search nodes and AI search tools.",
                Icon = 0xe8b6,
                IconColor = "#FF26A69A",
                Fields =
                [
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Base URL",
                        Placeholder = "https://searx.example.com",
                        HelpText = "Base URL of the SearXNG instance. The node appends '/search' automatically when needed.",
                    },
                ],
            }
        );
    }

    private static void RegisterSmtpTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "smtp",
                Category = CredentialsCategories.Messaging,
                DisplayName = "SMTP Email",
                Description = "Credentials for sending emails through an SMTP server. Used by direct email workflow nodes and email interaction channels.",
                Icon = 0xe0be,
                IconColor = "#FF2196F3",
                Fields =
                [
                    new()
                    {
                        Key = "host",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "SMTP Host",
                        Placeholder = "smtp.example.com",
                    },
                    new()
                    {
                        Key = "port",
                        Type = CredentialsFieldType.Text,
                        Required = false,
                        Label = "SMTP Port",
                        DefaultValue = "587",
                    },
                    new()
                    {
                        Key = "username",
                        Type = CredentialsFieldType.Text,
                        Required = false,
                        Label = "Username",
                    },
                    new()
                    {
                        Key = "password",
                        Type = CredentialsFieldType.Secret,
                        Required = false,
                        Label = "Password",
                    },
                    new()
                    {
                        Key = "from_email",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "From Email",
                        Placeholder = "noreply@example.com",
                    },
                    new()
                    {
                        Key = "from_name",
                        Type = CredentialsFieldType.Text,
                        Required = false,
                        Label = "From Name",
                        DefaultValue = "Agentivity",
                    },
                    new()
                    {
                        Key = "security",
                        Type = CredentialsFieldType.Text,
                        Required = false,
                        Label = "Security (auto, ssl, starttls or none)",
                        Placeholder = "auto",
                        DefaultValue = "auto",
                    },
                    new()
                    {
                        Key = "enable_ssl",
                        Type = CredentialsFieldType.Text,
                        Required = false,
                        Label = "Enable SSL",
                        DefaultValue = "true",
                    },
                ],
            }
        );
    }

    private static void RegisterImapTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "imap",
                Category = CredentialsCategories.Messaging,
                DisplayName = "Email Inbox (IMAP)",
                Description = "A mailbox to read through IMAP: the standard way to read e-mail, offered by nearly every provider (Gmail, Outlook, OVH, Infomaniak…). Used by the nodes and the agent tool that read, answer and file e-mails. Many providers want an app password rather than the account's own.",
                Icon = 0xe156,
                IconColor = "#FF2196F3",
                Fields =
                [
                    new()
                    {
                        Key = "host",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "IMAP Host",
                        Placeholder = "imap.example.com",
                    },
                    new()
                    {
                        Key = "port",
                        Type = CredentialsFieldType.Text,
                        Required = false,
                        Label = "IMAP Port",
                        DefaultValue = "993",
                    },
                    new()
                    {
                        Key = "username",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Username",
                        Placeholder = "me@example.com",
                    },
                    new()
                    {
                        Key = "password",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "Password (or app password)",
                    },
                    new()
                    {
                        Key = "security",
                        Type = CredentialsFieldType.Text,
                        Required = false,
                        Label = "Security (auto, ssl, starttls or none)",
                        Placeholder = "auto",
                        DefaultValue = "auto",
                    },
                ],
            }
        );
    }

    private static void RegisterHttpApiTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "http_api",
                Category = CredentialsCategories.Other,
                DisplayName = "HTTP API",
                Description = "The key or token of a web API, sent in a header of every call that uses this connection: the HTTP Request step and the agent's HTTP Request tool. The key is kept here, never written in a step.",
                Icon = 0xe157,
                IconColor = "#FF607D8B",
                Fields =
                [
                    new()
                    {
                        Key = "header_name",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Header",
                        DefaultValue = "Authorization",
                        HelpText = "The header the API reads its key from: Authorization for a token, or the name the API's documentation gives, such as X-API-Key.",
                    },
                    new()
                    {
                        Key = "header_value",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "Value",
                        HelpText = "What the header carries, exactly as the API expects it: for a token, Bearer followed by the token; otherwise the key itself.",
                    },
                ],
            }
        );
    }

    private const string SlackGuide = """
        ## Connect Slack
        A Slack workspace admin can do this in five minutes.

        1. Go to https://api.slack.com/apps and choose **Create New App**, then **From scratch**.
        2. Open **OAuth & Permissions**. Under **Bot Token Scopes**, add:
           - `chat:write`: post, update and delete its messages
           - `channels:read` and `groups:read`: list channels
           - `channels:history` and `groups:history`: read messages
           - `files:write`: share files
           - `reactions:write`: add reactions
           - `users:read`: read people
        3. Choose **Install to Workspace**, then copy the **Bot User OAuth Token**. It starts with `xoxb-`.
        4. Invite the app to each channel: type `/invite` and its name there.

        To wait for replies, the app must also send its events here: copy the **Signing Secret** from **Basic Information**, turn **Socket Mode** off, and turn on **Event Subscriptions** with the `message.channels` event.
        """;

    private static void RegisterSlackTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "slack",
                Category = CredentialsCategories.Messaging,
                DisplayName = "Slack",
                Description = "A Slack bot token, for the Slack step and Slack channels.",
                TestedOnSave = true,
                Guide = SlackGuide,
                Icon = 0xe153,
                IconColor = "#FF4A154B",
                Fields =
                [
                    new()
                    {
                        Key = "bot_token",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "Bot Token",
                        Placeholder = "xoxb-...",
                        HelpText = "Slack bot token with permission to post messages to the target channel.",
                    },
                    new()
                    {
                        Key = "signing_secret",
                        Type = CredentialsFieldType.Secret,
                        Required = false,
                        Label = "Signing Secret",
                        HelpText = "Slack signing secret used to validate inbound webhook events for true human-in-the-loop responses.",
                    },
                ],
            }
        );
    }

    private static void RegisterHubSpotTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "hubspot",
                Category = CredentialsCategories.Other,
                DisplayName = "HubSpot",
                Description = "A HubSpot service key, for the HubSpot step.",
                Icon = 0xf051d,
                IconColor = "#FFFF7A59",
                TestedOnSave = true,
                Guide = """
                    ## Connect HubSpot
                    A HubSpot super admin can do this in five minutes.

                    1. In HubSpot, open **Settings**, then **Integrations**, then **Service Keys**.
                    2. Create a key and give it these scopes:
                       - `crm.objects.contacts.read` and `.write`
                       - `crm.objects.companies.read` and `.write`
                       - `crm.objects.deals.read` and `.write`
                       - `crm.objects.tickets.read` and `.write`
                       - `crm.objects.owners.read`
                       - `crm.lists.read`
                       - the scopes for notes and tasks, if you add them
                    3. Copy the key and paste it here.

                    An access token from an existing private app works too. HubSpot no longer lets you create those.
                    """,
                Fields =
                [
                    new()
                    {
                        Key = "token",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "Service key",
                        HelpText = "From HubSpot: Settings, Integrations, Service Keys.",
                    },
                ],
            }
        );
    }

    private static void RegisterNotionTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "notion",
                Category = CredentialsCategories.Other,
                DisplayName = "Notion",
                Description = "A Notion integration token, for the Notion step.",
                Icon = 0xe605,
                IconColor = "#FF37352F",
                TestedOnSave = true,
                Guide = """
                    ## Connect Notion
                    A Notion workspace owner can do this in five minutes.

                    1. Follow https://developers.notion.com/docs/create-a-notion-integration to create a token for this workspace.
                    2. Give it the capabilities to read, update and insert content.
                    3. Copy the token and paste it here.
                    4. **Share each page or database with it.** In Notion, open the page, choose **•••**, then **Add connections**, and pick it. Pages under a shared page are shared too.

                    Without step 4, Notion answers that the page cannot be found.
                    """,
                Fields =
                [
                    new()
                    {
                        Key = "token",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "Token",
                        HelpText = "The Notion integration's secret token.",
                    },
                ],
            }
        );
    }

    private static void RegisterOpenAiTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "openai",
                Category = CredentialsCategories.AiModels,
                DisplayName = "OpenAI",
                Description = "Credentials for OpenAI models (GPT-4o, o3, etc.) and OpenAI-compatible endpoints (LM Studio, Ollama, Groq, Azure OpenAI…).",
                Icon = 0xec35, // smart_toy
                IconColor = "#FF10A37F", // OpenAI green
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = false,
                        Label = "API Key",
                        Placeholder = "sk-...",
                        HelpText = "Your OpenAI API key. Leave empty for local servers like LM Studio or Ollama.",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Base URL",
                        DefaultValue = "https://api.openai.com/v1",
                        HelpText = "API endpoint URL. Change for Azure OpenAI or local servers.",
                    },
                    new()
                    {
                        Key = "model",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Model",
                        HelpText = "The model this connection uses, exactly as the provider names it: choose it in the list the provider gives once the key is entered. A step can still choose another one.",
                    },
                ],
            }
        );
    }

    private static void RegisterAnthropicTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "anthropic",
                Category = CredentialsCategories.AiModels,
                DisplayName = "Anthropic",
                Description = "Credentials for Anthropic Claude models (claude-opus-4, claude-sonnet-4, etc.).",
                Icon = 0xec35, // smart_toy
                IconColor = "#FFD4A27F", // Anthropic warm tone
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "sk-ant-...",
                        HelpText = "Your Anthropic API key from console.anthropic.com.",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Base URL",
                        DefaultValue = "https://api.anthropic.com",
                        HelpText = "The address of the Anthropic API. Keep it unless you go through a proxy, or Anthropic moves it.",
                    },
                    new()
                    {
                        Key = "model",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Model",
                        HelpText = "The model this connection uses, exactly as the provider names it: choose it in the list the provider gives once the key is entered. A step can still choose another one.",
                    },
                ],
            }
        );
    }

    private static void RegisterOpenRouterTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "openrouter",
                Category = CredentialsCategories.AiModels,
                DisplayName = "OpenRouter",
                Description = "Models of many providers through your own OpenRouter account, paid there. Uses an OpenAI-compatible API — works with any LLM node.",
                Icon = 0xec35, // smart_toy
                IconColor = "#FF6467F2",
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "sk-or-...",
                        HelpText = "Your OpenRouter key, from openrouter.ai/settings/keys. Connecting your account fills it in for you.",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Base URL",
                        DefaultValue = "https://openrouter.ai/api/v1",
                        HelpText = "OpenRouter API endpoint. Leave as default.",
                    },
                    new()
                    {
                        Key = "model",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Model",
                        HelpText = "The model this connection uses, exactly as the provider names it: choose it in the list the provider gives once the key is entered. A step can still choose another one.",
                    },
                ],
            }
        );
    }

    private static void RegisterDeepSeekTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "deepseek",
                Category = CredentialsCategories.AiModels,
                DisplayName = "DeepSeek",
                Description = "Credentials for DeepSeek AI models. Uses an OpenAI-compatible API — works with any LLM node.",
                Icon = 0xec35, // smart_toy
                IconColor = "#FF1A73E8", // blue
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "sk-...",
                        HelpText = "Your DeepSeek API key from platform.deepseek.com.",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Base URL",
                        DefaultValue = "https://api.deepseek.com/v1",
                        HelpText = "DeepSeek API endpoint. Leave as default unless using a proxy.",
                    },
                    new()
                    {
                        Key = "model",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Model",
                        HelpText = "The model this connection uses, exactly as the provider names it: choose it in the list the provider gives once the key is entered. A step can still choose another one.",
                    },
                ],
            }
        );
    }

    private static void RegisterXAiTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "xai",
                Category = CredentialsCategories.AiModels,
                DisplayName = "xAI / Grok",
                Description = "Credentials for xAI Grok models. Uses an OpenAI-compatible API — works with any LLM node.",
                Icon = 0xec35, // smart_toy
                IconColor = "#FF000000", // black
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "xai-...",
                        HelpText = "Your xAI API key from console.x.ai.",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Base URL",
                        DefaultValue = "https://api.x.ai/v1",
                        HelpText = "xAI API endpoint. Leave as default unless using a proxy.",
                    },
                    new()
                    {
                        Key = "model",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Model",
                        HelpText = "The model this connection uses, exactly as the provider names it: choose it in the list the provider gives once the key is entered. A step can still choose another one.",
                    },
                ],
            }
        );
    }

    private static void RegisterGeminiTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "gemini",
                Category = CredentialsCategories.AiModels,
                DisplayName = "Google Gemini",
                Description = "Credentials for Google Gemini models via AI Studio. The Gemini API format is handled automatically.",
                Icon = 0xec35, // smart_toy
                IconColor = "#FF4285F4", // Google blue
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "AIza...",
                        HelpText = "Your Google AI Studio API key from aistudio.google.com.",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Base URL",
                        DefaultValue = "https://generativelanguage.googleapis.com/v1beta",
                        HelpText = "Gemini API endpoint. Leave as default for Google AI Studio.",
                    },
                    new()
                    {
                        Key = "model",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Model",
                        HelpText = "The model this connection uses, exactly as the provider names it: choose it in the list the provider gives once the key is entered. A step can still choose another one.",
                    },
                ],
            }
        );
    }

    private static void RegisterWordPressTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "wordpress",
                Category = CredentialsCategories.Publishing,
                DisplayName = "WordPress",
                Description = "Credentials for WordPress sites using the REST API. Requires an Application Password for authentication. Used by nodes that publish posts, upload media, or manage WordPress content.",
                Icon = 0xef42, // article
                IconColor = "#FF2196F3", // blue
                Fields =
                [
                    new()
                    {
                        Key = "url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Site URL",
                        Placeholder = "https://example.com/wp-json/wp/v2/",
                        HelpText = "WordPress REST API endpoint. Usually your-site.com/wp-json/wp/v2/",
                    },
                    new()
                    {
                        Key = "username",
                        Type = CredentialsFieldType.Text,
                        Required = true,
                        Label = "Username",
                        HelpText = "WordPress username with publishing permissions.",
                    },
                    new()
                    {
                        Key = "app_password",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "Application Password",
                        HelpText = "Generate in WordPress: Users > Your Profile > Application Passwords.",
                    },
                ],
            }
        );
    }

    private static void RegisterOpenAiImageTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "openai_image",
                Category = CredentialsCategories.AiModels,
                DisplayName = "OpenAI Image",
                Description = "Credentials for OpenAI's image generation API (DALL-E, GPT-Image). Used by nodes that generate images from text prompts.",
                Icon = 0xe3f4, // image
                IconColor = "#FF4CAF50", // green
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        Placeholder = "sk-...",
                        HelpText = "Your OpenAI API key with image generation access.",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = false,
                        Label = "Base URL",
                        DefaultValue = "https://api.openai.com/v1",
                        HelpText = "API endpoint URL. Usually the default OpenAI endpoint.",
                    },
                ],
            }
        );
    }

    private static void RegisterRecraftTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "recraft",
                Category = CredentialsCategories.AiModels,
                DisplayName = "Recraft",
                Description = "A Recraft API key, for the Recraft Model of an AI Image Generator: illustrations, brand styles and vector art.",
                Icon = 0xe40a, // palette
                IconColor = "#FF0F0F0F",
                Fields =
                [
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API Key",
                        HelpText = "Made in Recraft, under API keys (https://www.recraft.ai/app/api/api-keys). It draws only while your account has API units.",
                    },
                    new()
                    {
                        Key = "base_url",
                        Type = CredentialsFieldType.Url,
                        Required = false,
                        Label = "Base URL",
                        DefaultValue = RecraftBaseUrl,
                        HelpText = "Recraft's API address. Keep the default.",
                    },
                ],
            }
        );
    }

    /// <summary>Where Recraft's API answers, for a Recraft connection that names no address.</summary>
    public const string RecraftBaseUrl = "https://external.api.recraft.ai/v1";

    private static void RegisterSupabaseTemplate()
    {
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "supabase",
                Category = CredentialsCategories.Data,
                DisplayName = "Supabase",
                Description = "A Supabase project's address and API key, for the Supabase step and the Supabase storage node.",
                Icon = 0xe1db, // storage
                IconColor = "#FF00C853", // green
                Fields =
                [
                    new()
                    {
                        Key = "supabase_url",
                        Type = CredentialsFieldType.Url,
                        Required = true,
                        Label = "Supabase URL",
                        Placeholder = "https://xxxxx.supabase.co",
                        HelpText = "Your Supabase project URL from project settings.",
                    },
                    new()
                    {
                        Key = "api_key",
                        Type = CredentialsFieldType.Secret,
                        Required = true,
                        Label = "API key",
                        Placeholder = "sb_secret_...",
                        HelpText = "From Supabase: Settings, API Keys. A secret key (sb_secret_...) reaches every table; a publishable or anon key only what row level security allows.",
                    },
                ],
            }
        );
    }

    private static void RegisterTypeformTemplate() =>
        RegisterTokenTemplate(
            "typeform",
            "Typeform",
            "A Typeform personal access token, for the Typeform step and trigger.",
            0xe4ff,
            "#FF262627",
            """
            ## Connect Typeform
            1. Open https://admin.typeform.com/user/tokens and press **Generate a new token**.
            2. Give it a name and these scopes: **Forms: Read**, **Responses: Read** (and **Write** to delete responses), **Webhooks: Read** and **Write** for the trigger.
            3. Copy the token (it starts with `tfp_`) and paste it here. Typeform shows it only once.

            The trigger uses Typeform's webhooks, which need a paid Typeform plan.
            """,
            "Personal access token",
            "From Typeform: your account, Personal tokens."
        );

    private static void RegisterTallyTemplate() =>
        RegisterTokenTemplate(
            "tally",
            "Tally",
            "A Tally API key, for the Tally step and trigger.",
            0xe256,
            "#FF0F172A",
            """
            ## Connect Tally
            1. In Tally, open **Settings**, then **API keys** (https://tally.so/settings/api-keys).
            2. Press **Create API key** and copy it (it starts with `tly-`). Tally shows it only once.
            3. Paste it here.

            The key acts for you, with your access to your workspaces.
            """,
            "API key",
            "From Tally: Settings, API keys."
        );

    private static void RegisterCalendlyTemplate() =>
        RegisterTokenTemplate(
            "calendly",
            "Calendly",
            "A Calendly personal access token, for the Calendly step and triggers.",
            0xe23f,
            "#FF006BFF",
            """
            ## Connect Calendly
            1. In Calendly, open **Integrations & apps**, then **API and webhooks** (https://calendly.com/integrations/api_webhooks).
            2. Under **Personal access tokens**, press **Generate new token** and give it a name. If Calendly asks for scopes, allow reading users, event types and scheduled events, writing scheduled events and scheduling links, and reading and writing webhooks.
            3. Copy the token and paste it here. Calendly shows it only once.

            The token acts for you: your event types and your meetings.
            """,
            "Personal access token",
            "From Calendly: Integrations, API and webhooks."
        );

    private static void RegisterCalComTemplate() =>
        RegisterTokenTemplate(
            "calcom",
            "Cal.com",
            "A Cal.com API key, for the Cal.com step and triggers.",
            0xf06bb,
            "#FF111827",
            """
            ## Connect Cal.com
            1. In Cal.com, open **Settings**, then **Developer**, then **API keys**.
            2. Press **New**, give it a name and an expiry (or none), and press **Save**.
            3. Copy the key (it starts with `cal_live_`, or `cal_` for a test key) and paste it here. Cal.com shows it only once.
            """,
            "API key",
            "From Cal.com: Settings, Developer, API keys."
        );

    private static void RegisterAsanaTemplate() =>
        RegisterTokenTemplate(
            "asana",
            "Asana",
            "An Asana personal access token, for the Asana step.",
            0xe114,
            "#FFF06A6A",
            """
            ## Connect Asana
            1. Open https://app.asana.com/0/my-apps (in Asana: your profile, **My settings**, **Apps**, **Manage developer apps**).
            2. Under **Personal access tokens**, press **Create new token**, give it a name and accept the terms.
            3. Copy the token and paste it here. Asana shows it only once.

            The token acts for you, with your access to your workspaces and projects.
            """,
            "Personal access token",
            "From Asana: My settings, Apps, Developer apps."
        );

    private static void RegisterClickUpTemplate() =>
        RegisterTokenTemplate(
            "clickup",
            "ClickUp",
            "A ClickUp personal API token, for the ClickUp step and triggers.",
            0xe646,
            "#FF7B68EE",
            """
            ## Connect ClickUp
            1. In ClickUp, open your avatar, then **Settings**, then **Apps** (https://app.clickup.com/settings/apps).
            2. Under **API Token**, press **Generate** (or **Copy** when you have one).
            3. Paste it here: it starts with `pk_`.

            The token acts for you, with your access to your workspaces.
            """,
            "API token",
            "From ClickUp: Settings, Apps, API Token (pk_…)."
        );

    private static void RegisterTodoistTemplate() =>
        RegisterTokenTemplate(
            "todoist",
            "Todoist",
            "A Todoist API token, for the Todoist step.",
            0xe15b,
            "#FFE44332",
            """
            ## Connect Todoist
            1. In Todoist, open **Settings**, then **Integrations**, then **Developer** (https://app.todoist.com/app/settings/integrations/developer).
            2. Copy your **API token** and paste it here.

            The token acts for you: your projects and your tasks.
            """,
            "API token",
            "From Todoist: Settings, Integrations, Developer."
        );

    private static void RegisterAttioTemplate() =>
        RegisterTokenTemplate(
            "attio",
            "Attio",
            "An Attio access token, for the Attio step and triggers.",
            0xe18f,
            "#FF1A1A1A",
            """
            ## Connect Attio
            1. In Attio, open **Workspace settings**, then **Developers**, then **Access tokens**, and press **Create token**.
            2. Give it the scopes of what it does: **Records** (read and write), **Object configuration** (read), **Notes** and **Tasks** (read and write), and **Webhooks** (read and write) for the triggers.
            3. Copy the token and paste it here.

            The token belongs to the workspace, not to a person.
            """,
            "Access token",
            "From Attio: Workspace settings, Developers, Access tokens."
        );

    private static void RegisterZendeskTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "zendesk",
                Category = CredentialsCategories.Other,
                DisplayName = "Zendesk",
                Description = "A Zendesk account, an agent's email address and an API token, for the Zendesk step and triggers.",
                Icon = 0xe302,
                IconColor = "#FF03363D",
                TestedOnSave = true,
                Guide = """
                    ## Connect Zendesk
                    1. In Zendesk, open the **Admin Center**, then **Apps and integrations**, then **APIs**, then **API tokens**, and press **Add API token**.
                    2. Copy the token and paste it below: Zendesk shows it once.
                    3. Give your Zendesk account (acme for acme.zendesk.com) and the email address of the agent the token acts as.

                    The token acts with that agent's access. For the triggers, the agent must be an admin: they make webhooks.
                    """,
                Fields =
                [
                    new() { Key = "subdomain", Type = CredentialsFieldType.Text, Required = true, Label = "Account", Placeholder = "acme", HelpText = "acme for acme.zendesk.com." },
                    new() { Key = "email", Type = CredentialsFieldType.Text, Required = true, Label = "Agent's email address", HelpText = "The agent the token acts as." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API token", HelpText = "From the Admin Center: Apps and integrations, APIs, API tokens." },
                ],
            }
        );

    private static void RegisterFreshdeskTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "freshdesk",
                Category = CredentialsCategories.Other,
                DisplayName = "Freshdesk",
                Description = "A Freshdesk help desk and an agent's API key, for the Freshdesk step.",
                Icon = 0xe186,
                IconColor = "#FF25C16F",
                TestedOnSave = true,
                Guide = """
                    ## Connect Freshdesk
                    1. In Freshdesk, press your profile picture (top right), then **Profile settings**.
                    2. Press **View API key**, then copy the key and paste it below.
                    3. Give your help desk's name: acme for acme.freshdesk.com, as in your browser's address.

                    The key acts for you, with your access as an agent.
                    """,
                Fields =
                [
                    new() { Key = "domain", Type = CredentialsFieldType.Text, Required = true, Label = "Help desk", Placeholder = "acme", HelpText = "acme for acme.freshdesk.com." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Freshdesk: Profile settings, View API key." },
                ],
            }
        );

    private static void RegisterIntercomTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "intercom",
                Category = CredentialsCategories.Other,
                DisplayName = "Intercom",
                Description = "An Intercom access token and its workspace's region, for the Intercom step.",
                Icon = 0xe2c3,
                IconColor = "#FF286EFA",
                TestedOnSave = true,
                Guide = """
                ## Connect Intercom
                1. In Intercom, open **Settings**, then **Integrations**, then **Developer Hub**, and press **New app**: give it a name and choose your workspace.
                2. In the app, open **Authentication** and copy the **Access token**. Paste it here.
                3. In **Authentication**, also check the app's permissions: read and write users and companies, read and write conversations, read admins.

                The token belongs to the workspace. Give its region too: us (the default), eu or au, as in the address you open Intercom at (app.eu.intercom.com is eu).
                """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From Intercom's Developer Hub: your app, Authentication." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Region", Placeholder = "us", HelpText = "us, eu or au: where the workspace is hosted." },
                ],
            }
        );

    private static void RegisterMondayTemplate() =>
        RegisterTokenTemplate(
            "monday",
            "monday.com",
            "A monday.com personal API token, for the monday.com step and triggers.",
            0xf059c,
            "#FFFF3D57",
            """
            ## Connect monday.com
            1. In monday.com, press your profile picture (top right), then **Developers**.
            2. Open **My access tokens**, press **Show**, then copy the token and paste it here.

            The token acts for you, with your access to the boards.
            """,
            "API token",
            "From monday.com: Developers, My access tokens."
        );

    private static void RegisterShopifyTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "shopify",
                Category = CredentialsCategories.Other,
                DisplayName = "Shopify",
                Description = "A Shopify store and the app installed on it, for the Shopify step and triggers.",
                Icon = 0xe59a,
                IconColor = "#FF5E8E3E",
                TestedOnSave = true,
                Guide = """
                    ## Connect Shopify
                    1. Open Shopify's **Dev Dashboard** (https://dev.shopify.com) with the account that owns your store, and press **Create app**.
                    2. Give the app the Admin API scopes of what it does: read_orders, read_products and write_products, read_customers and write_customers. Release the version.
                    3. Install the app on your store, then open its **Settings** and copy the **Client ID** and the **Client secret**. Paste them below.
                    4. Give your store's name: acme for acme.myshopify.com.

                    Shopify gives a token for the app that lasts a day; Agentivity asks it again when it ends. A custom app made in your store's admin before 2026 still works: paste its **Admin API access token** and its **API secret key** (as the client secret) instead.
                    """,
                Fields =
                [
                    new() { Key = "shop", Type = CredentialsFieldType.Text, Required = true, Label = "Store", Placeholder = "acme", HelpText = "acme for acme.myshopify.com." },
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = false, Label = "Client ID", HelpText = "From the Dev Dashboard: your app, Settings." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Client secret", HelpText = "From the Dev Dashboard: your app, Settings. Shopify signs its triggers with it." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = false, Label = "Admin API access token", HelpText = "Only for a custom app made in the store's admin: shpat_…" },
                ],
            }
        );

    private static void RegisterWooCommerceTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "woocommerce",
                Category = CredentialsCategories.Other,
                DisplayName = "WooCommerce",
                Description = "A WooCommerce store's address and a REST API key, for the WooCommerce step and triggers.",
                Icon = 0xe59a,
                IconColor = "#FF7F54B3",
                TestedOnSave = true,
                Guide = """
                    ## Connect WooCommerce
                    1. In your WordPress admin, open **WooCommerce**, then **Settings**, then **Advanced**, then **REST API**, and press **Add key**.
                    2. Give it a description, choose the user it acts as, and the permissions: **Read/Write** for steps that change things and for the triggers, **Read** otherwise.
                    3. Press **Generate API key**, then copy the **Consumer key** and the **Consumer secret** below: WooCommerce shows them once.
                    4. Give the store's address: shop.acme.com. It must answer over https.
                    """,
                Fields =
                [
                    new() { Key = "store", Type = CredentialsFieldType.Text, Required = true, Label = "Store address", Placeholder = "shop.acme.com", HelpText = "The address of the WordPress site, without https://." },
                    new() { Key = "consumer_key", Type = CredentialsFieldType.Text, Required = true, Label = "Consumer key", HelpText = "It starts with ck_." },
                    new() { Key = "consumer_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Consumer secret", HelpText = "It starts with cs_." },
                ],
            }
        );

    private static void RegisterKlaviyoTemplate() =>
        RegisterTokenTemplate(
            "klaviyo",
            "Klaviyo",
            "A Klaviyo private API key, for the Klaviyo step.",
            0xe3c3,
            "#FF232426",
            """
            ## Connect Klaviyo
            1. In Klaviyo, open **Settings**, then **Account**, then **API keys**, and press **Create private API key**.
            2. Give it the access of what it does: **Profiles**, **Lists**, **Subscriptions** and **Events** (full access), **Campaigns** and **Accounts** (read).
            3. Copy the key (it starts with pk_) and paste it here: Klaviyo shows it once.
            """,
            "Private API key",
            "From Klaviyo: Settings, Account, API keys."
        );

    private static void RegisterActiveCampaignTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "activecampaign",
                Category = CredentialsCategories.Other,
                DisplayName = "ActiveCampaign",
                Description = "An ActiveCampaign account and its API key, for the ActiveCampaign step and triggers.",
                Icon = 0xe138,
                IconColor = "#FF004CFF",
                TestedOnSave = true,
                Guide = """
                    ## Connect ActiveCampaign
                    1. In ActiveCampaign, open **Settings**, then **Developer**.
                    2. Copy the **Key** and paste it below.
                    3. Give the account from the **URL** shown above it: acme for https://acme.api-us1.com.

                    The key acts for you, with your access in ActiveCampaign.
                    """,
                Fields =
                [
                    new() { Key = "account", Type = CredentialsFieldType.Text, Required = true, Label = "Account", Placeholder = "acme", HelpText = "acme for acme.api-us1.com, as in the API URL." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From ActiveCampaign: Settings, Developer." },
                ],
            }
        );

    private static void RegisterWebflowTemplate() =>
        RegisterTokenTemplate(
            "webflow",
            "Webflow",
            "A Webflow site API token, for the Webflow step and triggers.",
            0xe6dd,
            "#FF146EF5",
            """
            ## Connect Webflow
            1. In Webflow, open the site's **Site settings**, then **Apps & integrations**, then **API access**, and press **Generate API token**.
            2. Give it the scopes of what it does: **Sites** (read and write, for the triggers), **CMS** (read and write), **Forms** (read), and **Ecommerce** (read) for the orders.
            3. Copy the token and paste it here: Webflow shows it once.

            The token reaches this site only. One unused for a year stops working.
            """,
            "Site API token",
            "From Webflow: Site settings, Apps & integrations, API access."
        );

    private static void RegisterContentfulTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "contentful",
                Category = CredentialsCategories.Other,
                DisplayName = "Contentful",
                Description = "A Contentful personal access token and its region, for the Contentful step and triggers.",
                Icon = 0xe0a2,
                IconColor = "#FF0033A3",
                TestedOnSave = true,
                Guide = """
                ## Connect Contentful
                1. In Contentful, open your profile (top right), then **Account settings**, then **CMA tokens**, and press **Create personal access token**.
                2. Give it a name and an expiry, then copy the token (it starts with CFPAT-) and paste it here: Contentful shows it once.

                The token acts for you, with your role in each space. For the triggers, you must be allowed to manage the space's webhooks. Give the region too: us (the default), or eu when you open Contentful at app.eu.contentful.com.
                """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Personal access token", HelpText = "From Contentful: Account settings, CMA tokens." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Region", Placeholder = "us", HelpText = "us or eu: where the spaces are hosted." },
                ],
            }
        );

    private static void RegisterTwilioTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "twilio",
                Category = CredentialsCategories.Other,
                DisplayName = "Twilio",
                Description = "A Twilio account's SID and Auth Token, for the Twilio step and trigger.",
                Icon = 0xe5c9,
                IconColor = "#FFF22F46",
                TestedOnSave = true,
                Guide = """
                    ## Connect Twilio
                    1. Open the Twilio Console (https://console.twilio.com): the **Account Info** box shows the **Account SID** and the **Auth Token**.
                    2. Copy both below. The Auth Token is the one Twilio signs incoming messages with: an API key cannot stand for it.
                    3. To send by WhatsApp, the number must be enabled for WhatsApp in Twilio (or use Twilio's WhatsApp sandbox to try).

                    The trigger gives one of the account's numbers the address for its incoming messages, and gives it back what it had when the trigger goes.
                    """,
                Fields =
                [
                    new() { Key = "account_sid", Type = CredentialsFieldType.Text, Required = true, Label = "Account SID", Placeholder = "AC…", HelpText = "From the Twilio Console: Account Info." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Auth Token", HelpText = "From the Twilio Console: Account Info." },
                ],
            }
        );

    private static void RegisterWhatsAppTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "whatsapp",
                Category = CredentialsCategories.Other,
                DisplayName = "WhatsApp Business",
                Description = "A WhatsApp Business number at Meta, with a system user's token, for the WhatsApp step and trigger.",
                Icon = 0xe153,
                IconColor = "#FF25D366",
                TestedOnSave = true,
                Guide = """
                    ## Connect WhatsApp Business
                    1. In Meta's App Dashboard (https://developers.facebook.com/apps), make an app of type **Business** and add **WhatsApp** to it. Your business number appears under **WhatsApp**, **API Setup**: copy its **Phone number ID** and the **WhatsApp Business Account ID** below.
                    2. In **Meta Business Settings**, **System users**, make a system user, give it the app and the WhatsApp account, then **Generate new token** with the permissions **whatsapp_business_messaging** and **whatsapp_business_management**. Paste the token below.
                    3. For the trigger, copy the app's secret (App Dashboard, **App settings**, **Basic**, **App secret**) below: Meta signs each message received with it.

                    The trigger points the business number's messages to Agentivity, and takes that back when it goes.
                    """,
                Fields =
                [
                    new() { Key = "phone_number_id", Type = CredentialsFieldType.Text, Required = true, Label = "Phone number ID", HelpText = "From the App Dashboard: WhatsApp, API Setup." },
                    new() { Key = "waba_id", Type = CredentialsFieldType.Text, Required = false, Label = "WhatsApp Business Account ID", HelpText = "From the App Dashboard: WhatsApp, API Setup. For the templates and the trigger." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "System user token", HelpText = "From Meta Business Settings: System users, Generate new token." },
                    new() { Key = "app_secret", Type = CredentialsFieldType.Secret, Required = false, Label = "App secret", HelpText = "From the App Dashboard: App settings, Basic. For the trigger." },
                ],
            }
        );

    private static void RegisterSendGridTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "sendgrid",
                Category = CredentialsCategories.Other,
                DisplayName = "SendGrid",
                Description = "A SendGrid API key, for the SendGrid step and triggers.",
                Icon = 0xe464,
                IconColor = "#FF1A82E2",
                TestedOnSave = true,
                Guide = """
                    ## Connect SendGrid
                    1. In SendGrid, open **Settings**, then **API Keys**, and press **Create API Key**.
                    2. Give it **Restricted Access** with what it does: **Mail Send** (full), **Marketing** (full) for contacts and lists, **Template Engine** (read), and **Mail Settings** (full) for the triggers.
                    3. Copy the key (it starts with SG.) and paste it below: SendGrid shows it once.
                    4. For a subuser hosted in the EU, give eu as the region.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From SendGrid: Settings, API Keys." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Region", Placeholder = "us", HelpText = "us, or eu for an EU subuser." },
                ],
            }
        );

    private static void RegisterPostmarkTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "postmark",
                Category = CredentialsCategories.Other,
                DisplayName = "Postmark",
                Description = "A Postmark server's API token, for the Postmark step and triggers.",
                Icon = 0xe2c8,
                IconColor = "#FFFFDE00",
                TestedOnSave = true,
                Guide = """
                    ## Connect Postmark
                    1. In Postmark, open the **server** that sends your email, then **API Tokens**.
                    2. Copy the **Server API token** and paste it below.

                    The token reaches that server only. The trigger Email received gives the server's inbound hook the address, and gives it back what it had when the trigger goes.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Server API token", HelpText = "From Postmark: the server, API Tokens." },
                ],
            }
        );

    private static void RegisterMailgunTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "mailgun",
                Category = CredentialsCategories.Other,
                DisplayName = "Mailgun",
                Description = "A Mailgun API key and sending domain, for the Mailgun step and triggers.",
                Icon = 0xe3cf,
                IconColor = "#FFF06B66",
                TestedOnSave = true,
                Guide = """
                    ## Connect Mailgun
                    1. In Mailgun, press your name (top right), then **API Security**, and press **Add new key**. Copy the key and paste it below.
                    2. Give the sending domain, as in **Sending**, **Domains**: mg.acme.co.
                    3. Give the region: us, or eu when you open Mailgun at app.eu.mailgun.com.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Mailgun: API Security." },
                    new() { Key = "domain", Type = CredentialsFieldType.Text, Required = true, Label = "Sending domain", Placeholder = "mg.acme.co", HelpText = "As in Mailgun: Sending, Domains." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Region", Placeholder = "us", HelpText = "us or eu: where the account is hosted." },
                ],
            }
        );

    private static void RegisterMollieTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "mollie",
                Category = CredentialsCategories.Other,
                DisplayName = "Mollie",
                Description = "A Mollie API key, or an organization access token with its profile, for the Mollie step and triggers.",
                Icon = 0xe482,
                IconColor = "#FF0A0A0A",
                TestedOnSave = true,
                Guide = """
                    ## Connect Mollie
                    1. In Mollie, open **Developers**, then **API keys**, and copy the **Live API key** (live_…), or the **Test API key** (test_…) to try. Paste it below.
                    2. The triggers need an **organization access token** instead (access_…), made in **Developers**, **Organization access tokens**, with payments, refunds, customers, payment links, profiles and webhooks. Give then the website profile's ID (pfl_…) too, and say whether it is for test mode.

                    A refund is never an agent's own choice: only a workflow's step makes one.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key or access token", HelpText = "live_…, test_…, or an organization access token (access_…)." },
                    new() { Key = "profile_id", Type = CredentialsFieldType.Text, Required = false, Label = "Profile ID", Placeholder = "pfl_…", HelpText = "Only with an organization access token: the website profile it works for." },
                    new() { Key = "test_mode", Type = CredentialsFieldType.Boolean, Required = false, Label = "Test mode", HelpText = "Only with an organization access token: work on test payments." },
                ],
            }
        );

    private static void RegisterPayPalTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "paypal",
                Category = CredentialsCategories.Other,
                DisplayName = "PayPal",
                Description = "A PayPal app's client ID and secret, for the PayPal step and triggers.",
                Icon = 0xe19f,
                IconColor = "#FF003087",
                TestedOnSave = true,
                Guide = """
                    ## Connect PayPal
                    1. Open the PayPal Developer Dashboard (https://developer.paypal.com/dashboard), choose **Live** (or **Sandbox** to try), then **Apps & Credentials**, and make an app of type **Merchant**.
                    2. Copy its **Client ID** and **Secret** below, and say which environment they are of: live or sandbox.
                    3. In the app's settings, turn on what it does: **Invoicing**, **Transaction search** and **Webhooks**.

                    PayPal gives a token for the app that lasts some hours; Agentivity asks it again when it ends. A refund is never an agent's own choice: only a workflow's step makes one.
                    """,
                Fields =
                [
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "Client ID", HelpText = "From the Developer Dashboard: Apps & Credentials, your app." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Secret", HelpText = "From the same app." },
                    new() { Key = "environment", Type = CredentialsFieldType.Text, Required = false, Label = "Environment", Placeholder = "live", HelpText = "live, or sandbox for the test credentials." },
                ],
            }
        );

    private static void RegisterPennylaneTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "pennylane",
                Category = CredentialsCategories.Other,
                DisplayName = "Pennylane",
                Description = "A Pennylane company API token, for the Pennylane step and triggers.",
                Icon = 0xe50d,
                IconColor = "#FF00B67A",
                TestedOnSave = true,
                Guide = """
                    ## Connect Pennylane
                    1. In Pennylane (Essential plan or higher, as an admin), open **Settings**, then **Connectivity**, then **Developers**, and press **Generate an API token**.
                    2. Choose **Read and write** for steps that draft invoices or add customers (**Read only** otherwise), and its expiry.
                    3. Copy the token and paste it here: Pennylane shows it once.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API token", HelpText = "From Pennylane: Settings, Connectivity, Developers." },
                ],
            }
        );

    private static void RegisterQontoTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "qonto",
                Category = CredentialsCategories.Other,
                DisplayName = "Qonto",
                Description = "A Qonto organization's login and secret key, for the Qonto step and trigger.",
                Icon = 0xe040,
                IconColor = "#FF1D1D1B",
                TestedOnSave = true,
                Guide = """
                    ## Connect Qonto
                    1. In Qonto, open **Settings**, then **Integrations and partnerships**, then **API key**, and press **Generate**.
                    2. Copy the **login** (your organization's name with a number, such as acme-1234) and the **secret key** below.

                    The key reads the accounts and attaches receipts. It never moves money: transfers stay in Qonto, where they are approved.
                    """,
                Fields =
                [
                    new() { Key = "login", Type = CredentialsFieldType.Text, Required = true, Label = "Login", Placeholder = "acme-1234", HelpText = "From Qonto: Integrations and partnerships, API key." },
                    new() { Key = "secret_key", Type = CredentialsFieldType.Secret, Required = true, Label = "Secret key", HelpText = "From the same page." },
                ],
            }
        );

    private static void RegisterZoomTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "zoom",
                Category = CredentialsCategories.Other,
                DisplayName = "Zoom",
                Description = "A Zoom Server-to-Server OAuth app of the account, for the Zoom step and triggers.",
                Icon = 0xe6a8,
                IconColor = "#FF0B5CFF",
                TestedOnSave = true,
                Guide = """
                    ## Connect Zoom
                    1. As the account's admin, open the Zoom App Marketplace (https://marketplace.zoom.us), then **Develop**, **Build App**, and choose **Server-to-Server OAuth**.
                    2. In **App Credentials**, copy the **Account ID**, **Client ID** and **Client Secret** below.
                    3. In **Scopes**, add what it does: meetings (read and write), users (read), cloud recordings (read), and for the triggers the Marketplace event subscriptions (write).
                    4. For the triggers, copy the **Secret Token** from the app's **Features** page below: Zoom signs its events with it.
                    5. Activate the app.
                    6. Give the email address of the user whose meetings the steps use by default: such an app works for the whole account, not as one person.

                    Zoom gives a token for the app that lasts an hour; Agentivity asks it again when it ends.
                    """,
                Fields =
                [
                    new() { Key = "account_id", Type = CredentialsFieldType.Text, Required = true, Label = "Account ID", HelpText = "From the app: App Credentials." },
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "Client ID", HelpText = "From the app: App Credentials." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Client secret", HelpText = "From the app: App Credentials." },
                    new() { Key = "user_email", Type = CredentialsFieldType.Text, Required = false, Label = "Default user", Placeholder = "anna@acme.co", HelpText = "Whose meetings the steps use when they name no one." },
                    new() { Key = "secret_token", Type = CredentialsFieldType.Secret, Required = false, Label = "Secret token", HelpText = "From the app: Features, Access. For the triggers." },
                ],
            }
        );

    private static void RegisterDropboxTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "dropbox",
                Category = CredentialsCategories.Other,
                DisplayName = "Dropbox",
                Description = "A Dropbox account, for the Dropbox step. You connect it by signing in with Dropbox.",
                Icon = 0xe16f,
                IconColor = "#FF0061FE",
                OAuthProvider = OAuthProviders.Dropbox.Id,
                TestedOnSave = true,
                Guide = """
                    ## Connect Dropbox
                    Click **Connect with Dropbox**, sign in and allow what Agentivity asks: to read and write your files, and to share them. Agentivity never sees your password, and you can remove its access at any time in Dropbox: Settings, Connected apps.

                    ## With an app of your own
                    If this installation has no Agentivity Dropbox app, make one in Dropbox's App Console (https://www.dropbox.com/developers/apps): **Scoped access**, **Full Dropbox** (or **App folder** for a folder of its own). In **Permissions**, tick files.metadata.read, files.content.read, files.content.write and sharing.write. In **Settings**, add this instance's address followed by `/api/v1/oauth/callback` to the **Redirect URIs**, then give its **App key** and **App secret** here as the client ID and secret.
                    """,
                Fields =
                [
                    new() { Key = OAuthFields.ClientId, Type = CredentialsFieldType.Text, Required = false, Label = "App key (your own Dropbox app)", HelpText = "Only if this installation has no Agentivity Dropbox app." },
                    new() { Key = OAuthFields.ClientSecret, Type = CredentialsFieldType.Secret, Required = false, Label = "App secret (your own Dropbox app)" },
                    new() { Key = OAuthFields.AccessToken, Type = CredentialsFieldType.Secret, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.RefreshToken, Type = CredentialsFieldType.Secret, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.ExpiresAt, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.Scopes, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.Account, Required = false, SetByServer = true, Label = "Account" },
                    new() { Key = OAuthFields.Status, Required = false, SetByServer = true },
                ],
            }
        );

    private static void RegisterBoxTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "box",
                Category = CredentialsCategories.Other,
                DisplayName = "Box",
                Description = "A Box Custom App with Client Credentials Grant, for the Box step and triggers.",
                Icon = 0xe2a5,
                IconColor = "#FF0061D5",
                TestedOnSave = true,
                Guide = """
                    ## Connect Box
                    1. In Box's Developer Console (https://app.box.com/developers/console), make a **Custom App** with **Server Authentication (Client Credentials Grant)**.
                    2. In **Configuration**, choose **App Access Only** (or **App + Enterprise Access** to work as a user), tick **Read and write all files and folders** and **Manage webhooks**, and save.
                    3. In **Authorization**, submit the app: an admin of the Box enterprise approves it in the Admin Console.
                    4. Copy the **Client ID** and **Client Secret** below, with the **Enterprise ID** (from the app's General Settings).
                    5. The app works as its own service account: share with it the folders it uses.
                    6. For the triggers, open **Webhooks**, then **Manage signature keys**, generate the keys and copy the primary key (and the secondary one) below.

                    Box gives a token for the app that lasts an hour; Agentivity asks it again when it ends.
                    """,
                Fields =
                [
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "Client ID", HelpText = "From the app: Configuration, OAuth 2.0 Credentials." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Client secret", HelpText = "From the same place." },
                    new() { Key = "subject_id", Type = CredentialsFieldType.Text, Required = true, Label = "Enterprise ID", HelpText = "From the app: General Settings. Or a user ID, with user as the kind below." },
                    new() { Key = "subject_type", Type = CredentialsFieldType.Text, Required = false, Label = "Works as", Placeholder = "enterprise", HelpText = "enterprise (the app's service account), or user (the user whose ID is given)." },
                    new() { Key = "primary_key", Type = CredentialsFieldType.Secret, Required = false, Label = "Primary signature key", HelpText = "From the app: Webhooks, Manage signature keys. For the triggers." },
                    new() { Key = "secondary_key", Type = CredentialsFieldType.Secret, Required = false, Label = "Secondary signature key", HelpText = "From the same place, while a key is being changed." },
                ],
            }
        );

    private static void RegisterMiroTemplate() =>
        RegisterTokenTemplate(
            "miro",
            "Miro",
            "A Miro app's token for a team, for the Miro step.",
            0xe1b2,
            "#FFFFD02F",
            """
            ## Connect Miro
            1. In Miro, open your profile settings, then **Your apps**, and press **Create new app**. Leave **Expire user authorization token** unticked, so its token lasts.
            2. In the app's **Permissions**, tick boards:read and boards:write.
            3. Press **Install app and get OAuth token**, choose the team, and copy the token. Paste it here.

            The token works on the boards of that team.
            """,
            "Access token",
            "From the Miro app's settings: Install app and get OAuth token."
        );

    private static void RegisterZohoCrmTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "zoho_crm",
                Category = CredentialsCategories.Other,
                DisplayName = "Zoho CRM",
                Description = "A Zoho CRM Self Client and its organization, for the Zoho CRM step and triggers.",
                Icon = 0xe2ee,
                IconColor = "#FFE42527",
                TestedOnSave = true,
                Guide = """
                    ## Connect Zoho CRM
                    1. Open Zoho's API Console of your data center (https://api-console.zoho.eu for Europe, https://api-console.zoho.com for the US…), press **Add Client** and choose **Self Client**.
                    2. Copy its **Client ID** and **Client Secret** below.
                    3. Give your organization's ID, from Zoho CRM: **Setup**, **Company Details**, **Org ID**.
                    4. Give the data center: eu, us, in, au, jp, ca or cn, as in the address you open Zoho CRM at (crm.zoho.eu is eu).

                    Zoho gives a token for the Self Client that lasts an hour; Agentivity asks it again when it ends. With a renewal token of your own (made from the Self Client's Generate Code), give it too: it is used instead.
                    """,
                Fields =
                [
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "Client ID", HelpText = "From the Self Client in Zoho's API Console." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Client secret", HelpText = "From the same place." },
                    new() { Key = "org_id", Type = CredentialsFieldType.Text, Required = false, Label = "Org ID", HelpText = "From Zoho CRM: Setup, Company Details." },
                    new() { Key = "data_center", Type = CredentialsFieldType.Text, Required = false, Label = "Data center", Placeholder = "eu", HelpText = "eu, us, in, au, jp, ca or cn." },
                    new() { Key = "refresh_token", Type = CredentialsFieldType.Secret, Required = false, Label = "Renewal token (optional)", HelpText = "Only if you made one from the Self Client." },
                ],
            }
        );

    private static void RegisterCloseTemplate() =>
        RegisterTokenTemplate(
            "close",
            "Close",
            "A Close API key, for the Close step and triggers.",
            0xf06be,
            "#FF1463FF",
            """
            ## Connect Close
            1. In Close, open **Settings**, then **Developer**, then **API Keys**, and press **New API Key**.
            2. Copy the key and paste it here: Close shows it once.

            The key belongs to your user in the organization. The triggers need the right to manage webhooks.
            """,
            "API key",
            "From Close: Settings, Developer, API Keys."
        );

    private static void RegisterCopperTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "copper",
                Category = CredentialsCategories.Other,
                DisplayName = "Copper",
                Description = "A Copper API key and its owner's email address, for the Copper step and triggers.",
                Icon = 0xe486,
                IconColor = "#FFFF3465",
                TestedOnSave = true,
                Guide = """
                    ## Connect Copper
                    1. In Copper, open **Settings**, then **Integrations**, then **API Keys**, and press **Generate API Key**.
                    2. Copy the key below, with the email address of the user who made it: Copper asks for both with each call.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Copper: Settings, Integrations, API Keys." },
                    new() { Key = "email", Type = CredentialsFieldType.Text, Required = true, Label = "Email address", HelpText = "The email address of the user who made the key." },
                ],
            }
        );

    private static void RegisterFolkTemplate() =>
        RegisterTokenTemplate(
            "folk",
            "folk",
            "A folk API key, for the folk step and triggers.",
            0xe18b,
            "#FF1A1A1A",
            """
            ## Connect folk
            1. In folk, open the workspace's **Settings**, then **API**, and press **Create API key**.
            2. Copy the key and paste it here.

            The key works on the whole workspace.
            """,
            "API key",
            "From folk: Settings, API."
        );

    private static void RegisterLemlistTemplate() =>
        RegisterTokenTemplate(
            "lemlist",
            "lemlist",
            "A lemlist API key, for the lemlist step and triggers.",
            0xe36f,
            "#FF316BFF",
            """
            ## Connect lemlist
            1. In lemlist, open **Settings**, then **Integrations**, and press **Generate** next to the API key.
            2. Copy the key and paste it here: lemlist shows it once.

            The triggers need a user allowed to edit the team's integrations.
            """,
            "API key",
            "From lemlist: Settings, Integrations."
        );

    private static void RegisterLuccaTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "lucca",
                Category = CredentialsCategories.Other,
                DisplayName = "Lucca",
                Description = "A Lucca account and an API key, for the Lucca step.",
                Icon = 0xe0d6,
                IconColor = "#FF4C63F0",
                TestedOnSave = true,
                Guide = """
                    ## Connect Lucca
                    1. As an administrator of Lucca, open **Settings**, then **API keys**, and make a key. Lucca gives it a role of the same name.
                    2. In **Roles**, give that role what it reads: the **Directory** (people, departments) and **Absences** (leaves and requests).
                    3. Copy the key below, with your account: acme for acme.ilucca.net.

                    The key reads only: nothing is changed in Lucca.
                    """,
                Fields =
                [
                    new() { Key = "tenant", Type = CredentialsFieldType.Text, Required = true, Label = "Account", Placeholder = "acme", HelpText = "acme for acme.ilucca.net." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Lucca: Settings, API keys." },
                ],
            }
        );

    private static void RegisterBambooHrTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "bamboohr",
                Category = CredentialsCategories.Other,
                DisplayName = "BambooHR",
                Description = "A BambooHR company and an API key, for the BambooHR step and triggers.",
                Icon = 0xe0c8,
                IconColor = "#FF73C41D",
                TestedOnSave = true,
                Guide = """
                    ## Connect BambooHR
                    1. In BambooHR, press your name (bottom left), then **API Keys**, and press **Add New Key**.
                    2. Copy the key below: BambooHR shows it once. It acts with your access.
                    3. Give the company's domain: acme for acme.bamboohr.com.

                    The triggers need a user allowed to manage webhooks.
                    """,
                Fields =
                [
                    new() { Key = "company_domain", Type = CredentialsFieldType.Text, Required = true, Label = "Company domain", Placeholder = "acme", HelpText = "acme for acme.bamboohr.com." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From BambooHR: your name, API Keys." },
                ],
            }
        );

    private static void RegisterPersonioTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "personio",
                Category = CredentialsCategories.Other,
                DisplayName = "Personio",
                Description = "Personio API credentials, for the Personio step and triggers.",
                Icon = 0xe23f,
                IconColor = "#FF1E1E1E",
                TestedOnSave = true,
                Guide = """
                    ## Connect Personio
                    1. In Personio, open **Settings**, then **Integrations**, then **API credentials**, and press **Generate new credentials**.
                    2. Give them the access of what they do: persons (read), absences (read and write), recruiting (read), and webhooks (write) for the triggers.
                    3. Copy the **Client ID** and **Client secret** below: Personio shows the secret once.

                    Personio gives a token for them that lasts a day; Agentivity asks it again when it ends.
                    """,
                Fields =
                [
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "Client ID", HelpText = "From Personio: Settings, Integrations, API credentials." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Client secret", HelpText = "From the same place." },
                ],
            }
        );

    private static void RegisterGreenhouseTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "greenhouse",
                Category = CredentialsCategories.Other,
                DisplayName = "Greenhouse",
                Description = "Greenhouse Harvest v3 API credentials, for the Greenhouse step.",
                Icon = 0xe49c,
                IconColor = "#FF24A47F",
                TestedOnSave = true,
                Guide = """
                    ## Connect Greenhouse
                    1. In Greenhouse, open **Configure**, then **Dev Center**, then **API Credentials**, and press **Create new API credentials**.
                    2. Choose **Harvest V3 (OAuth)**, give them the scopes of what they do (candidates, applications, notes, jobs, users), and save.
                    3. Copy the **Client ID** and **Client secret** below: Greenhouse shows the secret once.
                    4. To write notes and moves as a person rather than as the integration, give that user's Greenhouse ID too.
                    """,
                Fields =
                [
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "Client ID", HelpText = "From Greenhouse: Dev Center, API Credentials." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Client secret", HelpText = "From the same place." },
                    new() { Key = "user_id", Type = CredentialsFieldType.Text, Required = false, Label = "Acts as user (optional)", HelpText = "A Greenhouse user's ID, whom the changes are written as." },
                ],
            }
        );

    private static void RegisterWorkableTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "workable",
                Category = CredentialsCategories.Other,
                DisplayName = "Workable",
                Description = "A Workable account and an access token, for the Workable step and triggers.",
                Icon = 0xe6f2,
                IconColor = "#FF00756A",
                TestedOnSave = true,
                Guide = """
                    ## Connect Workable
                    1. In Workable, open the menu (top right), then **Settings**, then **Integrations**, and press **Generate new token**.
                    2. Give it the scopes of what it does: r_jobs, r_candidates, w_candidates (and w_comments for comments).
                    3. Copy the token below: Workable shows it once. Give your account too: acme for acme.workable.com.

                    Workable signs its triggers' calls with this token.
                    """,
                Fields =
                [
                    new() { Key = "subdomain", Type = CredentialsFieldType.Text, Required = true, Label = "Account", Placeholder = "acme", HelpText = "acme for acme.workable.com." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From Workable: Settings, Integrations." },
                ],
            }
        );

    private static void RegisterGitLabTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "gitlab",
                Category = CredentialsCategories.Other,
                DisplayName = "GitLab",
                Description = "A GitLab access token, on gitlab.com or a GitLab of your own, for the GitLab step and triggers.",
                Icon = 0xe176,
                IconColor = "#FFFC6D26",
                TestedOnSave = true,
                Guide = """
                    ## Connect GitLab
                    1. In GitLab, press your avatar, then **Preferences**, then **Access tokens**, and press **Add new token** (or make a project's or group's access token in its **Settings**, **Access tokens**).
                    2. Give it the **api** scope and an expiry, then copy it below: GitLab shows it once.
                    3. On a GitLab of your own, give its address too (gitlab.acme.com): it must be reachable on the public web.

                    The triggers need a Maintainer of the project: they make its webhooks.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From GitLab: Preferences, Access tokens (api scope)." },
                    new() { Key = "host", Type = CredentialsFieldType.Text, Required = false, Label = "GitLab address", Placeholder = "gitlab.com", HelpText = "gitlab.com, or your own GitLab's address." },
                ],
            }
        );

    private static void RegisterSentryTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "sentry",
                Category = CredentialsCategories.Other,
                DisplayName = "Sentry",
                Description = "A Sentry auth token and organization, for the Sentry step and trigger.",
                Icon = 0xe115,
                IconColor = "#FF362D59",
                TestedOnSave = true,
                Guide = """
                    ## Connect Sentry
                    1. In Sentry, open **Settings**, then **Developer Settings**, then **Custom Integrations**, and make an **Internal Integration** with the permissions it needs: Issue & Event (read and write), Project (read and write, for the trigger). Copy its token below.
                    2. Give the organization's slug: acme for acme.sentry.io.
                    3. Give the region: us, or de when your organization is hosted in Europe.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Auth token", HelpText = "From Sentry: Developer Settings, your internal integration." },
                    new() { Key = "organization", Type = CredentialsFieldType.Text, Required = true, Label = "Organization", Placeholder = "acme", HelpText = "Its slug: acme for acme.sentry.io." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Region", Placeholder = "us", HelpText = "us, or de for Europe." },
                ],
            }
        );

    private static void RegisterVercelTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "vercel",
                Category = CredentialsCategories.Other,
                DisplayName = "Vercel",
                Description = "A Vercel access token, for a team when its ID is given, for the Vercel step and triggers.",
                Icon = 0xf055d,
                IconColor = "#FF000000",
                TestedOnSave = true,
                Guide = """
                    ## Connect Vercel
                    1. In Vercel, open **Account Settings**, then **Tokens**, and press **Create Token**. Choose the team it works on and its expiry.
                    2. Copy the token below: Vercel shows it once.
                    3. For a team, give its ID too (Team Settings, General: team_…).

                    The triggers need a Pro or Enterprise plan: Vercel's webhooks belong to them.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From Vercel: Account Settings, Tokens." },
                    new() { Key = "team_id", Type = CredentialsFieldType.Text, Required = false, Label = "Team ID", Placeholder = "team_…", HelpText = "From Vercel: Team Settings, General." },
                ],
            }
        );

    private static void RegisterPagerDutyTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "pagerduty",
                Category = CredentialsCategories.Other,
                DisplayName = "PagerDuty",
                Description = "A PagerDuty API key, with the email address changes are made as, for the PagerDuty step and triggers.",
                Icon = 0xe450,
                IconColor = "#FF06AC38",
                TestedOnSave = true,
                Guide = """
                    ## Connect PagerDuty
                    1. In PagerDuty, open **Integrations**, then **API Access Keys**, and press **Create New API Key** (Full access to change incidents; Read-only otherwise).
                    2. Copy the key below: PagerDuty shows it once.
                    3. Give the email address of the PagerDuty user the changes are made as (acknowledged, resolved, noted by them).
                    4. Give the region: us, or eu when your account is hosted in Europe.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From PagerDuty: Integrations, API Access Keys." },
                    new() { Key = "email", Type = CredentialsFieldType.Text, Required = false, Label = "Acts as (email address)", HelpText = "The PagerDuty user the changes are made as." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Region", Placeholder = "us", HelpText = "us, or eu for Europe." },
                ],
            }
        );

    private static void RegisterBitbucketTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "bitbucket",
                Category = CredentialsCategories.Other,
                DisplayName = "Bitbucket",
                Description = "A Bitbucket access token, for the Bitbucket step and triggers.",
                Icon = 0xe3df,
                IconColor = "#FF0052CC",
                TestedOnSave = true,
                Guide = """
                    ## Connect Bitbucket
                    1. In Bitbucket, open the workspace's (or a repository's) **Settings**, then **Access tokens**, and press **Create access token**.
                    2. Give it the scopes of what it does: repositories (read), pull requests (read and write), pipelines (read and write), and webhooks (read and write) for the triggers.
                    3. Copy the token below: Bitbucket shows it once. Give the workspace's slug too (acme for bitbucket.org/acme).
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From Bitbucket: Settings, Access tokens." },
                    new() { Key = "workspace", Type = CredentialsFieldType.Text, Required = false, Label = "Workspace", Placeholder = "acme", HelpText = "Its slug: acme for bitbucket.org/acme." },
                ],
            }
        );

    private static void RegisterHelpScoutTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "helpscout",
                Category = CredentialsCategories.Other,
                DisplayName = "Help Scout",
                Description = "A Help Scout app of your own, for the Help Scout step and triggers.",
                Icon = 0xe621,
                IconColor = "#FF1292EE",
                TestedOnSave = true,
                Guide = """
                    ## Connect Help Scout
                    1. In Help Scout, press your avatar, then **Your Profile**, then **My apps**, and press **Create My App**. Give it a name and any redirect address (https://example.com): it is not used.
                    2. Copy its **App ID** and **App Secret** below.

                    The app acts as you: what it does is written as your replies and notes. Help Scout gives a token for it that lasts two days; Agentivity asks it again when it ends.
                    """,
                Fields =
                [
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "App ID", HelpText = "From Help Scout: Your Profile, My apps." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "App Secret", HelpText = "From the same place." },
                ],
            }
        );

    private static void RegisterCrispTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "crisp",
                Category = CredentialsCategories.Other,
                DisplayName = "Crisp",
                Description = "A Crisp workspace's API token, for the Crisp step.",
                Icon = 0xe155,
                IconColor = "#FF1972F5",
                TestedOnSave = true,
                Guide = """
                    ## Connect Crisp
                    1. As the workspace's owner, open Crisp's **Settings**, then **Workspace Settings**, then **Advanced configuration**, and press **Generate Token** under **API Token**.
                    2. Copy the **identifier** and the **key** below: Crisp shows the key once.
                    3. Give the workspace's **website ID**, shown in its **Setup instructions**.
                    """,
                Fields =
                [
                    new() { Key = "identifier", Type = CredentialsFieldType.Text, Required = true, Label = "Identifier", HelpText = "From Crisp: Workspace Settings, Advanced configuration, API Token." },
                    new() { Key = "key", Type = CredentialsFieldType.Secret, Required = true, Label = "Key", HelpText = "From the same place." },
                    new() { Key = "website_id", Type = CredentialsFieldType.Text, Required = true, Label = "Website ID", HelpText = "From Crisp: Workspace Settings, Setup instructions." },
                ],
            }
        );

    private static void RegisterGorgiasTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "gorgias",
                Category = CredentialsCategories.Other,
                DisplayName = "Gorgias",
                Description = "A Gorgias account, an admin's email address and API key, for the Gorgias step and triggers.",
                Icon = 0xe33a,
                IconColor = "#FF161616",
                TestedOnSave = true,
                Guide = """
                    ## Connect Gorgias
                    1. As an admin of Gorgias, open **Settings**, then **REST API**, and copy the **API key**.
                    2. Give it below with your email address in Gorgias, and the account: acme for acme.gorgias.com.

                    Replies are written as you.
                    """,
                Fields =
                [
                    new() { Key = "domain", Type = CredentialsFieldType.Text, Required = true, Label = "Account", Placeholder = "acme", HelpText = "acme for acme.gorgias.com." },
                    new() { Key = "email", Type = CredentialsFieldType.Text, Required = true, Label = "Email address", HelpText = "Yours, in Gorgias." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Gorgias: Settings, REST API." },
                ],
            }
        );

    private static void RegisterFrontTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "front",
                Category = CredentialsCategories.Other,
                DisplayName = "Front",
                Description = "A Front API token, for the Front step.",
                Icon = 0xe07d,
                IconColor = "#FFA857F1",
                TestedOnSave = true,
                Guide = """
                    ## Connect Front
                    1. As an admin of Front, open **Settings**, then **Developers**, then **API tokens**, and press **Create API token**.
                    2. Choose the workspaces it reaches and what it may do: read, write, and send for replies.
                    3. Copy the token below.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API token", HelpText = "From Front: Settings, Developers, API tokens." },
                ],
            }
        );

    private static void RegisterLiveChatTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "livechat",
                Category = CredentialsCategories.Other,
                DisplayName = "LiveChat",
                Description = "A LiveChat personal access token, for the LiveChat step and triggers.",
                Icon = 0xe4fa,
                IconColor = "#FFFF5100",
                TestedOnSave = true,
                Guide = """
                    ## Connect LiveChat
                    1. Open LiveChat's **Developer Console** (https://platform.text.com/console), then **Settings**, then **Authorization**, then **Personal Access Tokens**, and press **Create new token** with the scopes of what it does (chats read and write, and webhooks for the triggers).
                    2. Copy the **Account ID** and the **token** below.
                    3. For the triggers, make an app in the same console and copy its **Client ID** below: LiveChat's webhooks belong to an app.
                    4. When your account is hosted in Europe, give fra as the region.
                    """,
                Fields =
                [
                    new() { Key = "account_id", Type = CredentialsFieldType.Text, Required = true, Label = "Account ID", HelpText = "From the Developer Console: Personal Access Tokens." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Personal access token", HelpText = "From the same place." },
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = false, Label = "App client ID", HelpText = "For the triggers: an app of yours in the Developer Console." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Region", Placeholder = "dal", HelpText = "fra for an account hosted in Europe." },
                ],
            }
        );

    private static void RegisterYousignTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "yousign",
                Category = CredentialsCategories.Other,
                DisplayName = "Yousign",
                Description = "A Yousign API key, for the Yousign step and triggers.",
                Icon = 0xf04f3,
                IconColor = "#FF6C4CF1",
                TestedOnSave = true,
                Guide = """
                    ## Connect Yousign
                    1. In Yousign, open **API**, then **API keys**, and make a key for the **production** (or for the **sandbox**, to try it out: a key reaches its own environment only).
                    2. Copy it below, and say which environment it is for.

                    Yousign's API needs a Plus, Pro or Scale plan, and its triggers a production key: Yousign makes webhooks with one only.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Yousign: API, API keys." },
                    new() { Key = "environment", Type = CredentialsFieldType.Text, Required = false, Label = "Environment", Placeholder = "production", HelpText = "production, or sandbox for a sandbox key." },
                ],
            }
        );

    private static void RegisterPandaDocTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "pandadoc",
                Category = CredentialsCategories.Other,
                DisplayName = "PandaDoc",
                Description = "A PandaDoc API key, for the PandaDoc step and triggers.",
                Icon = 0xe1bf,
                IconColor = "#FF248567",
                TestedOnSave = true,
                Guide = """
                    ## Connect PandaDoc
                    1. In PandaDoc, open **Settings**, then **Integrations**, then **API** (the Developer Dashboard), and make an API key.
                    2. Copy it below.

                    A sandbox key lets you try it out: its documents are marked [DEV], and go only to email addresses of your own domain. A production key needs PandaDoc's Enterprise plan.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From PandaDoc: Settings, Integrations, API." },
                ],
            }
        );

    private static void RegisterSellsyTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "sellsy",
                Category = CredentialsCategories.Other,
                DisplayName = "Sellsy",
                Description = "A Sellsy personal API client, for the Sellsy step.",
                Icon = 0xe52f,
                IconColor = "#FF1F5EA8",
                TestedOnSave = true,
                Guide = """
                    ## Connect Sellsy
                    1. In Sellsy, open the **Developer** page (https://www.sellsy.fr/developer/api-v2) and make an API client of the **personal** kind, with the permissions of what it does (companies, contacts, quotes, invoices, opportunities).
                    2. Copy its **client ID** and **client secret** below.

                    The client acts as you. Sellsy gives a token for it that lasts an hour; Agentivity asks it again when it ends.
                    """,
                Fields =
                [
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "Client ID", HelpText = "From Sellsy: the Developer page, a personal API client." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Client secret", HelpText = "From the same place." },
                ],
            }
        );

    private static void RegisterAxonautTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "axonaut",
                Category = CredentialsCategories.Other,
                DisplayName = "Axonaut",
                Description = "An Axonaut API key, for the Axonaut step.",
                Icon = 0xe50d,
                IconColor = "#FFFF6A3D",
                TestedOnSave = true,
                Guide = """
                    ## Connect Axonaut
                    1. In Axonaut, open **Settings** (the wrench), then **API**, and press **Show your API key**.
                    2. Copy it below.

                    The key reaches the whole account.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Axonaut: Settings, API." },
                ],
            }
        );

    private static void RegisterDocuSignTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "docusign",
                Category = CredentialsCategories.Other,
                DisplayName = "DocuSign",
                Description = "A DocuSign account, for the DocuSign step and triggers. You connect it by signing in with DocuSign.",
                Icon = 0xe2d4,
                IconColor = "#FF4C00FF",
                OAuthProvider = OAuthProviders.DocuSign.Id,
                TestedOnSave = true,
                Guide = """
                    ## Connect DocuSign
                    Click **Connect with DocuSign**, sign in and allow what Agentivity asks: to send and read your envelopes. Agentivity never sees your password, and you can remove its access at any time in DocuSign: My Profile, Connected Apps.

                    Your default account is used; give an **account ID** (Settings, Apps and Keys) for another one.

                    ## For the triggers
                    DocuSign's triggers make a Connect configuration, which only an admin of the account can do, signed with a Connect key DocuSign makes in its own settings only. As an admin, open DocuSign's **Settings**, then **Connect**, then **Connect Keys**, press **Add Secret Key**, and copy it below: DocuSign shows it once.

                    ## With an app of your own
                    If this installation has no Agentivity DocuSign app, make one in DocuSign's **Apps and Keys**: an integration key with a secret key, and this instance's address followed by `/api/v1/oauth/callback` as its redirect URI. Give the integration key and the secret key here as the client ID and secret. A DocuSign developer account cannot be connected: its sign-in is another one.
                    """,
                Fields =
                [
                    new() { Key = "account_id", Type = CredentialsFieldType.Text, Required = false, Label = "Account ID", HelpText = "Only for an account other than your default one." },
                    new() { Key = "connect_key", Type = CredentialsFieldType.Secret, Required = false, Label = "Connect key", HelpText = "For the triggers: from DocuSign, Settings, Connect, Connect Keys (an admin's)." },
                    new() { Key = OAuthFields.ClientId, Type = CredentialsFieldType.Text, Required = false, Label = "Integration key (your own DocuSign app)", HelpText = "Only if this installation has no Agentivity DocuSign app." },
                    new() { Key = OAuthFields.ClientSecret, Type = CredentialsFieldType.Secret, Required = false, Label = "Secret key (your own DocuSign app)" },
                    new() { Key = OAuthFields.AccessToken, Type = CredentialsFieldType.Secret, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.RefreshToken, Type = CredentialsFieldType.Secret, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.ExpiresAt, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.Scopes, Required = false, SetByServer = true },
                    new() { Key = OAuthFields.Account, Required = false, SetByServer = true, Label = "Account" },
                    new() { Key = OAuthFields.Status, Required = false, SetByServer = true },
                ],
            }
        );

    private static void RegisterBaserowTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "baserow",
                Category = CredentialsCategories.Other,
                DisplayName = "Baserow",
                Description = "A Baserow database token, for the Baserow step.",
                Icon = 0xe63c,
                IconColor = "#FF5190EF",
                TestedOnSave = true,
                Guide = """
                    ## Connect Baserow
                    1. In Baserow, press the workspace's name, then **Settings**, then **Database tokens**, and press **Create token +**.
                    2. Choose the workspace and what it may do (create, read, update, delete) on which tables, and copy it below: Baserow shows it once.
                    3. For a Baserow of your own, give its address (reachable on the public web); leave it empty for baserow.io.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Database token", HelpText = "From Baserow: Settings, Database tokens." },
                    new() { Key = "host", Type = CredentialsFieldType.Text, Required = false, Label = "Address of your own Baserow", Placeholder = "https://baserow.acme.com", HelpText = "Empty for baserow.io." },
                ],
            }
        );

    private static void RegisterNocoDbTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "nocodb",
                Category = CredentialsCategories.Other,
                DisplayName = "NocoDB",
                Description = "A NocoDB API token, for the NocoDB step and triggers.",
                Icon = 0xf0798,
                IconColor = "#FF4351E8",
                TestedOnSave = true,
                Guide = """
                    ## Connect NocoDB
                    1. In NocoDB, open **Account Settings**, then **Tokens**, and press **Create New API Token**, with what it does: records (read and write), and webhooks (read and write) for the triggers.
                    2. Copy it below.
                    3. For a NocoDB of your own, give its address (reachable on the public web); leave it empty for app.nocodb.com.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API token", HelpText = "From NocoDB: Account Settings, Tokens." },
                    new() { Key = "host", Type = CredentialsFieldType.Text, Required = false, Label = "Address of your own NocoDB", Placeholder = "https://nocodb.acme.com", HelpText = "Empty for app.nocodb.com." },
                ],
            }
        );

    private static void RegisterCodaTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "coda",
                Category = CredentialsCategories.Other,
                DisplayName = "Coda",
                Description = "A Coda API token, for the Coda step.",
                Icon = 0xe2e9,
                IconColor = "#FFF46A54",
                TestedOnSave = true,
                Guide = """
                    ## Connect Coda
                    1. In Coda, open **Account settings**, then **API settings**, and press **Generate API token**.
                    2. Give it read and write access, to every doc or only to the docs or tables it works on, and copy it below.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API token", HelpText = "From Coda: Account settings, API settings." },
                ],
            }
        );

    private static void RegisterSmartSuiteTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "smartsuite",
                Category = CredentialsCategories.Other,
                DisplayName = "SmartSuite",
                Description = "A SmartSuite API key and workspace ID, for the SmartSuite step and triggers.",
                Icon = 0xe6af,
                IconColor = "#FFFF5757",
                TestedOnSave = true,
                Guide = """
                    ## Connect SmartSuite
                    1. In SmartSuite, open your profile's menu, then **API Key** (or the **API Token** part of your profile), and copy the key below. It acts as you.
                    2. Give the workspace's ID: the eight characters after app.smartsuite.com/ in its address.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From SmartSuite: your profile, API Key." },
                    new() { Key = "workspace_id", Type = CredentialsFieldType.Text, Required = true, Label = "Workspace ID", Placeholder = "sv25cxf2", HelpText = "The eight characters after app.smartsuite.com/ in its address." },
                ],
            }
        );

    private static void RegisterPostHogTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "posthog",
                Category = CredentialsCategories.Other,
                DisplayName = "PostHog",
                Description = "A PostHog personal API key and project, for the PostHog step and trigger.",
                Icon = 0xe347,
                IconColor = "#FF1D4AFF",
                TestedOnSave = true,
                Guide = """
                    ## Connect PostHog
                    1. In PostHog, open **Settings**, then **Personal API keys**, and press **Create personal API key**, for this project, with the scopes of what it does: query, insight, person and feature flag (read), and destinations (write) for the trigger.
                    2. Copy it below: PostHog shows it once.
                    3. Give the project's **ID**, and its **token** (phc_…) to capture events or evaluate flags: both in **Settings**, **Project**.
                    4. For PostHog's EU cloud give eu.posthog.com as the host; for a PostHog of your own, its address (reachable on the public web).
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Personal API key", HelpText = "From PostHog: Settings, Personal API keys (phx_...)." },
                    new() { Key = "project_id", Type = CredentialsFieldType.Text, Required = true, Label = "Project ID", HelpText = "From PostHog: Settings, Project." },
                    new() { Key = "project_token", Type = CredentialsFieldType.Text, Required = false, Label = "Project token", Placeholder = "phc_...", HelpText = "To capture events and evaluate flags: Settings, Project." },
                    new() { Key = "host", Type = CredentialsFieldType.Text, Required = false, Label = "Host", Placeholder = "us.posthog.com", HelpText = "eu.posthog.com for the EU cloud, or your own PostHog." },
                ],
            }
        );

    private static void RegisterMixpanelTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "mixpanel",
                Category = CredentialsCategories.Other,
                DisplayName = "Mixpanel",
                Description = "A Mixpanel service account and project, for the Mixpanel step.",
                Icon = 0xe0cc,
                IconColor = "#FF7856FF",
                TestedOnSave = true,
                Guide = """
                    ## Connect Mixpanel
                    1. In Mixpanel, open **Organization settings**, then **Service Accounts**, and add one with a role that reads (and imports, for sending events), for this project.
                    2. Copy its **username** and **secret** below: Mixpanel shows the secret once.
                    3. Give the project's **ID** (Project settings, Overview), and its **token** (Project settings, Access Keys) to set profiles.
                    4. Give its data residency: us, eu or in.
                    """,
                Fields =
                [
                    new() { Key = "username", Type = CredentialsFieldType.Text, Required = true, Label = "Service account username", HelpText = "From Mixpanel: Organization settings, Service Accounts." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Service account secret", HelpText = "From the same place." },
                    new() { Key = "project_id", Type = CredentialsFieldType.Text, Required = true, Label = "Project ID", HelpText = "From Mixpanel: Project settings, Overview." },
                    new() { Key = "project_token", Type = CredentialsFieldType.Text, Required = false, Label = "Project token", HelpText = "To set profiles: Project settings, Access Keys." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Data residency", Placeholder = "us", HelpText = "us, eu or in." },
                ],
            }
        );

    private static void RegisterPlausibleTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "plausible",
                Category = CredentialsCategories.Other,
                DisplayName = "Plausible",
                Description = "A Plausible Stats API key, for the Plausible step.",
                Icon = 0xe4f9,
                IconColor = "#FF5850EC",
                TestedOnSave = true,
                Guide = """
                    ## Connect Plausible
                    1. In Plausible, open **Account settings**, then **API Keys**, and make a key of the **Stats API** kind (a Business plan feature).
                    2. Copy it below: Plausible shows it once.
                    3. For a Plausible of your own, give its address (reachable on the public web); leave it empty for plausible.io.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Stats API key", HelpText = "From Plausible: Account settings, API Keys." },
                    new() { Key = "host", Type = CredentialsFieldType.Text, Required = false, Label = "Address of your own Plausible", Placeholder = "https://stats.acme.com", HelpText = "Empty for plausible.io." },
                ],
            }
        );

    private static void RegisterAmplitudeTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "amplitude",
                Category = CredentialsCategories.Other,
                DisplayName = "Amplitude",
                Description = "An Amplitude project's API key and secret key, for the Amplitude step.",
                Icon = 0xe083,
                IconColor = "#FF1E61F0",
                TestedOnSave = true,
                Guide = """
                    ## Connect Amplitude
                    1. In Amplitude, open **Settings**, then **Projects**, the project, and its **General** tab.
                    2. Copy its **API Key** and **Secret Key** below (a Manager or Admin can make them; the secret is shown once).
                    3. For a project in Amplitude's EU data center, give eu as the region.
                    """,
                Fields =
                [
                    new() { Key = "api_key", Type = CredentialsFieldType.Text, Required = true, Label = "API key", HelpText = "From Amplitude: Settings, Projects, the project, General." },
                    new() { Key = "secret_key", Type = CredentialsFieldType.Secret, Required = true, Label = "Secret key", HelpText = "From the same place." },
                    new() { Key = "region", Type = CredentialsFieldType.Text, Required = false, Label = "Region", Placeholder = "us", HelpText = "us, or eu for the EU data center." },
                ],
            }
        );

    private static void RegisterUmamiTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "umami",
                Category = CredentialsCategories.Other,
                DisplayName = "Umami",
                Description = "An Umami API key, for the Umami step.",
                Icon = 0xe4c3,
                IconColor = "#FF2C2C2C",
                TestedOnSave = true,
                Guide = """
                    ## Connect Umami
                    1. In Umami, open **Settings**, then **API keys**, and press **Create key**.
                    2. Copy it below.
                    3. For an Umami of your own, give its address (reachable on the public web); leave it empty for Umami Cloud.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Umami: Settings, API keys." },
                    new() { Key = "host", Type = CredentialsFieldType.Text, Required = false, Label = "Address of your own Umami", Placeholder = "https://umami.acme.com", HelpText = "Empty for Umami Cloud." },
                ],
            }
        );

    private static void RegisterAcuityTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "acuity",
                Category = CredentialsCategories.Other,
                DisplayName = "Acuity Scheduling",
                Description = "An Acuity Scheduling user ID and API key, for the Acuity step and triggers.",
                Icon = 0xe23f,
                IconColor = "#FF315B7D",
                TestedOnSave = true,
                Guide = """
                    ## Connect Acuity Scheduling
                    1. In Acuity, open **Integrations**, then **API**, and press **View credentials** (a Premium plan).
                    2. Copy the **User ID** and the **API Key** below.

                    Webhooks made by the triggers are signed with this key.
                    """,
                Fields =
                [
                    new() { Key = "user_id", Type = CredentialsFieldType.Text, Required = true, Label = "User ID", HelpText = "From Acuity: Integrations, API." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From the same place." },
                ],
            }
        );

    private static void RegisterSimplyBookTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "simplybook",
                Category = CredentialsCategories.Other,
                DisplayName = "SimplyBook.me",
                Description = "A SimplyBook.me company's API user key, for the SimplyBook.me step and triggers.",
                Icon = 0xe0f0,
                IconColor = "#FF0A8DCF",
                TestedOnSave = true,
                Guide = """
                    ## Connect SimplyBook.me
                    1. In SimplyBook.me, open **Custom Features** and turn on **API**.
                    2. In its **Settings**, open **API User Keys** and make a key for your user. Copy it below, with your company's login (acme for acme.simplybook.me) and your user's login.
                    3. For the triggers, copy the **secret key** shown in the same settings: SimplyBook.me signs its webhooks with it.
                    4. When your company's address ends in .it, .asia or .us, give it as the server.
                    """,
                Fields =
                [
                    new() { Key = "company", Type = CredentialsFieldType.Text, Required = true, Label = "Company login", Placeholder = "acme", HelpText = "acme for acme.simplybook.me." },
                    new() { Key = "login", Type = CredentialsFieldType.Text, Required = true, Label = "User login", HelpText = "Your user in SimplyBook.me." },
                    new() { Key = "api_key", Type = CredentialsFieldType.Secret, Required = true, Label = "API user key", HelpText = "From SimplyBook.me: Custom Features, API, API User Keys." },
                    new() { Key = "secret_key", Type = CredentialsFieldType.Secret, Required = false, Label = "Secret key", HelpText = "For the triggers: Custom Features, API, Settings." },
                    new() { Key = "server", Type = CredentialsFieldType.Text, Required = false, Label = "Server", Placeholder = "com", HelpText = "com, it, asia or us: the end of your company address." },
                ],
            }
        );

    private static void RegisterSetmoreTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "setmore",
                Category = CredentialsCategories.Other,
                DisplayName = "Setmore",
                Description = "A Setmore refresh token, for the Setmore step.",
                Icon = 0xf06bb,
                IconColor = "#FF2B78E4",
                TestedOnSave = true,
                Guide = """
                    ## Connect Setmore
                    1. Setmore gives its API on the Pro plan, on request: write to api@setmore.com from your account's email address.
                    2. Setmore answers with a **refresh token**: copy it below.

                    Agentivity asks Setmore an access token with it, for a week at a time.
                    """,
                Fields =
                [
                    new() { Key = "refresh_token", Type = CredentialsFieldType.Secret, Required = true, Label = "Refresh token", HelpText = "The one Setmore emailed." },
                    new() { Key = "account_id", Type = CredentialsFieldType.Text, Required = false, Label = "Account ID", HelpText = "Only when the token does not say it: Setmore gives it with the token." },
                ],
            }
        );

    private static void RegisterYouCanBookMeTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "youcanbookme",
                Category = CredentialsCategories.Other,
                DisplayName = "YouCanBookMe",
                Description = "A YouCanBookMe account ID and API key, for the YouCanBookMe step and triggers.",
                Icon = 0xf04f5,
                IconColor = "#FFF45D48",
                TestedOnSave = true,
                Guide = """
                    ## Connect YouCanBookMe
                    1. In YouCanBookMe, open **Account**, then **Security** (a Team plan; a team's owner's key).
                    2. Copy the **account ID** and the **API key** (ak_…) below.

                    Each trigger adds a webhook to its booking page's notifications, named "Agentivity: …"; deleting the trigger takes it away.
                    """,
                Fields =
                [
                    new() { Key = "account_id", Type = CredentialsFieldType.Text, Required = true, Label = "Account ID", HelpText = "From YouCanBookMe: Account, Security." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From the same place (ak_...)." },
                ],
            }
        );

    private static void RegisterZohoBookingsTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "zohobookings",
                Category = CredentialsCategories.Other,
                DisplayName = "Zoho Bookings",
                Description = "A Zoho Self Client and its refresh token, for the Zoho Bookings step.",
                Icon = 0xe485,
                IconColor = "#FFE42527",
                TestedOnSave = true,
                Guide = """
                    ## Connect Zoho Bookings
                    1. Open Zoho's API console (https://api-console.zoho.com), press **GET STARTED**, then **Self Client**, then **CREATE NOW**, and copy its **Client ID** and **Client Secret** below.
                    2. In its **Generate Code** tab, give the scope zohobookings.data.CREATE, make a code, and exchange it for a **refresh token** (Zoho's guide shows how), within three minutes.
                    3. Copy the refresh token below, and say your account's data center: us, eu, in, au, jp, ca or sa.
                    """,
                Fields =
                [
                    new() { Key = "client_id", Type = CredentialsFieldType.Text, Required = true, Label = "Client ID", HelpText = "From the Zoho API console: Self Client." },
                    new() { Key = "client_secret", Type = CredentialsFieldType.Secret, Required = true, Label = "Client secret", HelpText = "From the same place." },
                    new() { Key = "refresh_token", Type = CredentialsFieldType.Secret, Required = true, Label = "Refresh token", HelpText = "Made with the scope zohobookings.data.CREATE." },
                    new() { Key = "data_center", Type = CredentialsFieldType.Text, Required = false, Label = "Data center", Placeholder = "eu", HelpText = "us, eu, in, au, jp, ca or sa." },
                ],
            }
        );

    private static void RegisterPrestaShopTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "prestashop",
                Category = CredentialsCategories.Other,
                DisplayName = "PrestaShop",
                Description = "A PrestaShop shop's address and webservice key, for the PrestaShop step.",
                Icon = 0xe60c,
                IconColor = "#FFDF0067",
                TestedOnSave = true,
                Guide = """
                    ## Connect PrestaShop
                    1. In the shop's back office, open **Advanced Parameters**, then **Webservice**, and turn the webservice on (it needs URL rewriting).
                    2. Press **Add new webservice key**, press **Generate**, and tick what the key may do: GET on orders, order_details, order_states, products and customers; GET and PUT on stock_availables, to set stock; GET and POST on order_histories, to change an order's status. Save.
                    3. Copy the shop's address (shop.acme.com) and the key below.
                    """,
                Fields =
                [
                    new() { Key = "shop", Type = CredentialsFieldType.Text, Required = true, Label = "Shop address", Placeholder = "shop.acme.com", HelpText = "The address of the shop, without https://." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Webservice key", HelpText = "From the back office: Advanced Parameters, Webservice." },
                ],
            }
        );

    private static void RegisterBigCommerceTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "bigcommerce",
                Category = CredentialsCategories.Other,
                DisplayName = "BigCommerce",
                Description = "A BigCommerce store-level API account, for the BigCommerce step and triggers.",
                Icon = 0xe59c,
                IconColor = "#FF34313F",
                TestedOnSave = true,
                Guide = """
                    ## Connect BigCommerce
                    1. In the store's control panel, open **Settings**, then **Store-level API accounts**, and press **Create API account** (token type V2/V3 API token).
                    2. Give it the scopes it needs: **Orders**, **Products** and **Customers** set to modify (or read-only, to read only), and **Information & settings** read-only.
                    3. Save, then copy the **access token** below, and the store hash: in the **API path** shown, stores/**abc123**/v3/.
                    """,
                Fields =
                [
                    new() { Key = "store_hash", Type = CredentialsFieldType.Text, Required = true, Label = "Store hash", Placeholder = "abc123", HelpText = "In the API path: stores/abc123/v3/." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "Shown once, when the API account is made." },
                ],
            }
        );

    private static void RegisterPolarTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "polar",
                Category = CredentialsCategories.Other,
                DisplayName = "Polar",
                Description = "A Polar organization access token, for the Polar step and triggers.",
                Icon = 0xe0ee,
                IconColor = "#FF0062FF",
                TestedOnSave = true,
                Guide = """
                    ## Connect Polar
                    1. In Polar, open your organization's **Settings**, then **Access Tokens**, and press **Create token**.
                    2. Name it, choose when it ends, and give it the scopes Agentivity needs: products, orders, customers, subscriptions, refunds, checkouts and discounts, and webhooks for the triggers (read, and write for what it should change).
                    3. Copy the token (polar_oat_…) below. For Polar's sandbox, say sandbox as the environment.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From Polar: Settings, Access Tokens (polar_oat_...)." },
                    new() { Key = "environment", Type = CredentialsFieldType.Text, Required = false, Label = "Environment", Placeholder = "production", HelpText = "production or sandbox." },
                ],
            }
        );

    private static void RegisterPaddleTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "paddle",
                Category = CredentialsCategories.Other,
                DisplayName = "Paddle",
                Description = "A Paddle Billing API key, for the Paddle step and triggers.",
                Icon = 0xe482,
                IconColor = "#FFE5B800",
                TestedOnSave = true,
                Guide = """
                    ## Connect Paddle
                    1. In Paddle, open **Developer tools**, then **Authentication**, and make an **API key**.
                    2. Give it the permissions Agentivity needs: read (and write, for what it should change) on products, prices, customers, subscriptions and transactions; write on adjustments, to refund; and notification settings, for the triggers.
                    3. Copy the key (pdl_live_apikey_… or pdl_sdbx_apikey_…) below. A sandbox key goes with the sandbox environment.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From Paddle: Developer tools, Authentication." },
                    new() { Key = "environment", Type = CredentialsFieldType.Text, Required = false, Label = "Environment", Placeholder = "live", HelpText = "live or sandbox: the key's own." },
                ],
            }
        );

    private static void RegisterGumroadTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "gumroad",
                Category = CredentialsCategories.Other,
                DisplayName = "Gumroad",
                Description = "A Gumroad access token, for the Gumroad step and triggers.",
                Icon = 0xe570,
                IconColor = "#FFFF90E8",
                TestedOnSave = true,
                Guide = """
                    ## Connect Gumroad
                    1. In Gumroad, open **Settings**, then **Advanced**, and under **Applications** make an application (any name; its redirect address may be https://localhost).
                    2. Open it and press **Generate access token**.
                    3. Copy the token below.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From Gumroad: Settings, Advanced, Applications." },
                ],
            }
        );

    private static void RegisterBlueskyTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "bluesky",
                Category = CredentialsCategories.Other,
                DisplayName = "Bluesky",
                Description = "A Bluesky account's handle and an app password, for the Bluesky step.",
                Icon = 0xe16f,
                IconColor = "#FF1185FE",
                TestedOnSave = true,
                Guide = """
                    ## Connect Bluesky
                    1. In Bluesky, open **Settings**, then **Privacy and security**, then **App passwords**, and add one (never your account's own password).
                    2. Copy your **handle** (anna.bsky.social) and the **app password** below.

                    An account on a server of its own gives the server's address (bsky.social otherwise).
                    """,
                Fields =
                [
                    new() { Key = "identifier", Type = CredentialsFieldType.Text, Required = true, Label = "Handle", Placeholder = "anna.bsky.social", HelpText = "The account's handle, or its email address." },
                    new() { Key = "app_password", Type = CredentialsFieldType.Secret, Required = true, Label = "App password", HelpText = "From Bluesky: Settings, Privacy and security, App passwords." },
                    new() { Key = "service", Type = CredentialsFieldType.Text, Required = false, Label = "Server", Placeholder = "bsky.social", HelpText = "Only for an account on a server of its own." },
                ],
            }
        );

    private static void RegisterMastodonTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "mastodon",
                Category = CredentialsCategories.Other,
                DisplayName = "Mastodon",
                Description = "A Mastodon account's server and access token, for the Mastodon step.",
                Icon = 0xe2c3,
                IconColor = "#FF6364FF",
                TestedOnSave = true,
                Guide = """
                    ## Connect Mastodon
                    1. On your Mastodon server, open **Preferences**, then **Development**, and press **New application** (any name).
                    2. Give it the scopes **read**, **write** and **follow** (or only read, to read only), and save.
                    3. Open it, copy **Your access token** below, and say your server (mastodon.social, piaille.fr…).
                    """,
                Fields =
                [
                    new() { Key = "instance", Type = CredentialsFieldType.Text, Required = true, Label = "Server", Placeholder = "mastodon.social", HelpText = "Your account's server, without https://." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From Mastodon: Preferences, Development, your application." },
                ],
            }
        );

    private static void RegisterLinkedInTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "linkedin",
                Category = CredentialsCategories.Other,
                DisplayName = "LinkedIn",
                Description = "A LinkedIn access token of your own developer app, for the LinkedIn step: it lasts 60 days.",
                Icon = 0xe6f2,
                IconColor = "#FF0A66C2",
                TestedOnSave = true,
                Guide = """
                    ## Connect LinkedIn
                    1. On LinkedIn's developer site (https://www.linkedin.com/developers/apps), press **Create app**. LinkedIn asks for a company page to tie it to: one you manage.
                    2. In its **Products** tab, add **Share on LinkedIn** and **Sign In with LinkedIn using OpenID Connect**.
                    3. Open LinkedIn's **OAuth token generator** (Docs and tools, OAuth Token Tools), choose your app, tick **openid**, **profile** and **w_member_social**, sign in, and copy the **access token** below.

                    The token lasts 60 days: make a new one then, and save it here.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From LinkedIn's OAuth token generator: openid, profile, w_member_social." },
                ],
            }
        );

    private static void RegisterYouTubeTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "youtube",
                Category = CredentialsCategories.Other,
                DisplayName = "YouTube",
                Description = "A Google Cloud API key for YouTube Data API v3, for the YouTube step and trigger.",
                Icon = 0xe5c3,
                IconColor = "#FFFF0000",
                TestedOnSave = true,
                Guide = """
                    ## Connect YouTube
                    1. In the Google Cloud console (https://console.cloud.google.com), choose or make a project.
                    2. In **APIs and services**, **Library**, turn on **YouTube Data API v3**.
                    3. In **Credentials**, press **Create credentials**, then **API key**; restrict it to YouTube Data API v3, and copy it below.

                    It reads what is public on YouTube: no Google sign-in. A day gives 10,000 calls and 100 searches.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "API key", HelpText = "From the Google Cloud console: APIs and services, Credentials." },
                ],
            }
        );

    private static void RegisterGhostTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "ghost",
                Category = CredentialsCategories.Other,
                DisplayName = "Ghost",
                Description = "A Ghost site's address and a custom integration's Admin API key, for the Ghost step and triggers.",
                Icon = 0xe0a2,
                IconColor = "#FF738A94",
                TestedOnSave = true,
                Guide = """
                    ## Connect Ghost
                    1. In Ghost's admin, open **Settings**, then **Integrations**, and press **Add custom integration** (any name).
                    2. Copy its **Admin API key** (id:secret) below.
                    3. Copy the site's address too, as its **API URL** shows it (acme.ghost.io, or your own domain).
                    """,
                Fields =
                [
                    new() { Key = "site", Type = CredentialsFieldType.Text, Required = true, Label = "Site address", Placeholder = "acme.ghost.io", HelpText = "The integration's API URL, without https://." },
                    new() { Key = "admin_api_key", Type = CredentialsFieldType.Secret, Required = true, Label = "Admin API key", HelpText = "From Ghost: Settings, Integrations, your custom integration (id:secret)." },
                ],
            }
        );

    private static void RegisterFacebookPagesTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "facebook_pages",
                Category = CredentialsCategories.Other,
                DisplayName = "Facebook Pages",
                Description = "A Facebook Page's ID and a Page access token of your own Meta app, for the Facebook Pages step.",
                Icon = 0xe255,
                IconColor = "#FF1877F2",
                TestedOnSave = true,
                Guide = """
                    ## Connect a Facebook Page
                    Your own Meta app, left in development mode, acts on the Pages you manage: Meta reviews nothing.
                    1. On https://developers.facebook.com/apps, press **Create app** and choose the use case **Manage everything on your Page**.
                    2. Open **Tools**, **Graph API Explorer**: choose your app, add the permissions pages_show_list, pages_read_engagement, pages_manage_posts, pages_manage_engagement, pages_read_user_content and read_insights (and leads_retrieval with pages_manage_ads, for lead ads), and press **Generate Access Token**.
                    3. Open that token in the **Access Token Debugger** (the ⓘ beside it) and press **Extend Access Token**: copy the token of 60 days.
                    4. Back in the explorer, with that token, ask **me/accounts**: copy your Page's **id** and its **access_token** below. That Page token does not end.
                    """,
                Fields =
                [
                    new() { Key = "page_id", Type = CredentialsFieldType.Text, Required = true, Label = "Page ID", HelpText = "The Page's id, from me/accounts." },
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Page access token", HelpText = "The Page's access_token, from me/accounts with a token of 60 days." },
                ],
            }
        );

    private static void RegisterInstagramTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "instagram",
                Category = CredentialsCategories.Other,
                DisplayName = "Instagram",
                Description = "An Instagram professional account's token from your own Meta app, for the Instagram step: renewed while it is used.",
                Icon = 0xe4b6,
                IconColor = "#FFE1306C",
                TestedOnSave = true,
                Guide = """
                    ## Connect Instagram
                    Your own Meta app, left in development mode, acts on the Instagram accounts you add to it: Meta reviews nothing. The account is professional (business or creator).
                    1. On https://developers.facebook.com/apps, press **Create app** and choose the use case **Manage messaging and content on Instagram**.
                    2. In **API setup with Instagram business login**, add your Instagram account, then press **Generate token** beside it (with instagram_business_manage_insights, for the insights).
                    3. Copy the token below.

                    It lasts 60 days: Agentivity renews it each week while the connection is used. Unused for 60 days, it must be made again.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "From your app: API setup with Instagram business login, Generate token." },
                    new() { Key = Services.App.Connectors.ConnectorTokenRenewal.RenewedAtField, Required = false, SetByServer = true },
                ],
            }
        );

    private static void RegisterThreadsTemplate() =>
        CredentialsTemplateRegistry.Register(
            new CredentialsTemplate
            {
                Id = "threads",
                Category = CredentialsCategories.Other,
                DisplayName = "Threads",
                Description = "A Threads token from your own Meta app, for the Threads step: renewed while it is used.",
                Icon = 0xe081,
                IconColor = "#FF000000",
                TestedOnSave = true,
                Guide = """
                    ## Connect Threads
                    Your own Meta app, left in development mode, acts on your own Threads account: Meta reviews nothing.
                    1. On https://developers.facebook.com/apps, press **Create app** and choose the use case **Access the Threads API**.
                    2. In **App roles**, add yourself as a **Threads tester**, and accept the invitation in Threads (Settings, Account, Website permissions).
                    3. In the use case's **Settings**, generate a token for yourself (or with the Graph API Explorer) with threads_basic, threads_content_publish, threads_read_replies, threads_manage_replies, threads_manage_insights and threads_delete, and copy it below.
                    4. Copy the app's **secret** too (App settings, Basic): a token of an hour is then made one of 60 days.

                    Agentivity renews the token each week while the connection is used. Unused for 60 days, it must be made again.
                    """,
                Fields =
                [
                    new() { Key = "token", Type = CredentialsFieldType.Secret, Required = true, Label = "Access token", HelpText = "A token of your Threads tester account." },
                    new() { Key = "app_secret", Type = CredentialsFieldType.Secret, Required = false, Label = "App secret", HelpText = "From your app: App settings, Basic. Makes a token of an hour last 60 days." },
                    new() { Key = Services.App.Connectors.ConnectorTokenRenewal.RenewedAtField, Required = false, SetByServer = true },
                ],
            }
        );
}
