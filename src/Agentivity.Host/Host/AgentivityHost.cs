using Agentivity.Infrastructure.KnowledgeBases.Endpoints;
using Agentivity.Domain.Run;
using Agentivity.Host.Agentic;
using Agentivity.Host.Icons;
using Agentivity.Host.Identity;
using Agentivity.Host.Mcp;
using Agentivity.Host.AgUi;
using Agentivity.Host.Capabilities;
using Agentivity.Host.Voice;
using Agentivity.Host.Configs;
using Agentivity.Host.Credentials;
using Agentivity.Host.LlmConnections;
using Agentivity.Infrastructure.DataTables.Endpoints;
using Agentivity.Host.Entities;
using Agentivity.Host.Media;
using Agentivity.Host.Metadata;
using Agentivity.Host.Executions;
using Agentivity.Host.Runs;
using Agentivity.Host.Settings;
using Agentivity.Host.Templates;
using Agentivity.Host.Workflows;
using Agentivity.Infrastructure.Agentic.Agent;
using Agentivity.Infrastructure.Agentic.Agent.DependencyInjection;
using Agentivity.Infrastructure.Agentic.DependencyInjection;
using Agentivity.Infrastructure.Agentic.Team;
using Agentivity.Infrastructure.AgUi;
using Agentivity.Infrastructure.Core.DependencyInjection;
using Agentivity.Infrastructure.Fabric;
using Agentivity.Infrastructure.Features;
using Agentivity.Infrastructure.Hosting;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Interactions.Chat.DependencyInjection;
using Agentivity.Infrastructure.Interactions.DependencyInjection;
using Agentivity.Infrastructure.Interactions.Forms.DependencyInjection;
using Agentivity.Infrastructure.Modules;
using Agentivity.Infrastructure.Plugins;
using Agentivity.Infrastructure.Registry;
using Agentivity.Infrastructure.Stores;
using Agentivity.Infrastructure.Workflow.Catalog.DependencyInjection;
using Agentivity.Infrastructure.Workflow.Services.WorkflowManagement;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Observability.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;
using static Agentivity.Infrastructure.Http.ApiEndpointHelpers;
using SerilogOtlpProtocol = Serilog.Sinks.OpenTelemetry.OtlpProtocol;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Executions.Metrics;
using Agentivity.Infrastructure.Execution.Runs;

namespace Agentivity.Host.Host;

/// <summary>
/// Production <see cref="IAgentivityHost"/> — builds the real ASP.NET Core application
/// (real DI wiring, real HTTP endpoints), applying <paramref name="storeStub"/> overrides
/// (a no-op in production, fakes in integration tests) before <c>builder.Build()</c>.
/// </summary>
public sealed class AgentivityHost : IAgentivityHost
{
    private readonly WebApplication _app;

    public IApiStub ApiStub { get; }

    public IServiceProvider Services => _app.Services;

    /// <summary>The routes the application answers, as mapped — to read what they say about themselves (summaries).</summary>
    public IReadOnlyList<Microsoft.AspNetCore.Http.Endpoint> Endpoints => [.. ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints)];

    public AgentivityHost(IApiStub apiStub, IStoreStub storeStub, string[] args)
    {
        ApiStub = apiStub;

        var builder = WebApplication.CreateBuilder(args);
        // A stop (an update, the machine moved) leaves the server time to finish what it writes.
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));

        // The monitoring the client wired (Administration > Monitoring), as settings: read before the exporters are made.
        builder.Configuration.AddClientMonitoring();
        var openTelemetryConfig = builder.Configuration.GetSection("OpenTelemetry");
        var openTelemetryEndpoint = openTelemetryConfig["Endpoint"]?.TrimEnd('/');
        var openTelemetryProtocolName = openTelemetryConfig["Protocol"] ?? "HttpProtobuf";
        var openTelemetryServiceName = openTelemetryConfig["ServiceName"] ?? builder.Environment.ApplicationName;
        var openTelemetryHeaders = openTelemetryConfig
            .GetSection("Headers")
            .GetChildren()
            .Where(section => !string.IsNullOrWhiteSpace(section.Value) && !string.Equals(section.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(section => section.Key, section => section.Value!, StringComparer.OrdinalIgnoreCase);
        var openTelemetryHeadersString = openTelemetryHeaders.Count > 0 ? string.Join(",", openTelemetryHeaders.Select(static pair => $"{pair.Key}={pair.Value}")) : null;
        var openTelemetryProtocol = openTelemetryProtocolName.Equals("Grpc", StringComparison.OrdinalIgnoreCase) ? OtlpExportProtocol.Grpc : OtlpExportProtocol.HttpProtobuf;
        var serilogOpenTelemetryProtocol = openTelemetryProtocol == OtlpExportProtocol.Grpc ? SerilogOtlpProtocol.Grpc : SerilogOtlpProtocol.HttpProtobuf;
        var openTelemetryEnabled = !string.IsNullOrWhiteSpace(openTelemetryEndpoint);
        var configuredLogsEndpoint = openTelemetryConfig["LogsEndpoint"];
        var configuredTracesEndpoint = openTelemetryConfig["TracesEndpoint"];
        var configuredMetricsEndpoint = openTelemetryConfig["MetricsEndpoint"];
        var openTelemetryLogsEndpoint =
            !string.IsNullOrWhiteSpace(configuredLogsEndpoint) ? configuredLogsEndpoint
            : openTelemetryProtocol == OtlpExportProtocol.HttpProtobuf ? $"{openTelemetryEndpoint}/v1/logs"
            : openTelemetryEndpoint;
        var openTelemetryTracesEndpoint =
            !string.IsNullOrWhiteSpace(configuredTracesEndpoint) ? configuredTracesEndpoint
            : openTelemetryProtocol == OtlpExportProtocol.HttpProtobuf ? $"{openTelemetryEndpoint}/v1/traces"
            : openTelemetryEndpoint;
        var openTelemetryMetricsEndpoint =
            !string.IsNullOrWhiteSpace(configuredMetricsEndpoint) ? configuredMetricsEndpoint
            : openTelemetryProtocol == OtlpExportProtocol.HttpProtobuf ? $"{openTelemetryEndpoint}/v1/metrics"
            : openTelemetryEndpoint;

        // Read custom Logs configuration from appsettings.json
        var logsConfig = builder.Configuration.GetSection("Logs").Get<LogsOptions>() ?? new LogsOptions();

        // Calculate absolute path for logs (relative to repository root)
        var repoRoot = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", ".."));
        if (!Directory.Exists(Path.Combine(repoRoot, "src")))
        {
            repoRoot = Directory.GetCurrentDirectory();
        }

        var logFilePath = Path.Combine(repoRoot, logsConfig.Path);
        var logDirectory = Path.GetDirectoryName(logFilePath);
        if (!string.IsNullOrEmpty(logDirectory))
        {
            Directory.CreateDirectory(logDirectory);
        }

        // Parse RollingInterval from string
        var rollingInterval = logsConfig.RollingInterval switch
        {
            "Infinite" => RollingInterval.Infinite,
            "Year" => RollingInterval.Year,
            "Month" => RollingInterval.Month,
            "Day" => RollingInterval.Day,
            "Hour" => RollingInterval.Hour,
            "Minute" => RollingInterval.Minute,
            _ => RollingInterval.Day,
        };

        // ✅ Configure Serilog with calculated path
        builder.Host.UseSerilog(
            (context, services, configuration) =>
            {
                configuration
                    .ReadFrom.Configuration(context.Configuration)
                    .ReadFrom.Services(services)
                    .Enrich.FromLogContext()
                    // Information is the noisiest level in practice (routine "listing X" / "loading Y"
                    // chatter) without being as actionable as Debug (detailed diagnostics) or
                    // Warning/Error. MinimumLevel is a threshold and can't skip a level in the middle
                    // of the hierarchy, so this drops Information specifically while leaving every
                    // other level untouched, across all sinks below.
                    // Except the line of each request ("HTTP GET / responded 401 in …"): without it, which request a page
                    // or a call got is lost.
                    .Filter.ByExcluding(logEvent => logEvent.Level == LogEventLevel.Information && !IsRequestLine(logEvent))
                    .WriteTo.File(path: logFilePath, rollingInterval: rollingInterval, retainedFileCountLimit: logsConfig.RetainedFileCountLimit, outputTemplate: logsConfig.OutputTemplate, fileSizeLimitBytes: logsConfig.FileSizeLimitBytes, rollOnFileSizeLimit: logsConfig.RollOnFileSizeLimit);

                if (openTelemetryEnabled)
                {
                    configuration.WriteTo.OpenTelemetry(options =>
                    {
                        options.Endpoint = openTelemetryLogsEndpoint!;
                        options.Protocol = serilogOpenTelemetryProtocol;
                        options.Headers = openTelemetryHeaders;
                        options.ResourceAttributes = new Dictionary<string, object> { ["service.name"] = openTelemetryServiceName };
                    });
                }
            }
        );

        // Configure Kestrel to allow long-running requests (workflows can take minutes)
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(30);
            options.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(5);
        });

        builder
            .Services.AddInfrastructure(builder.Configuration)
            .AddInfrastructureWorkflow(builder.Configuration)
            .AddInteractionsInfrastructure(builder.Configuration) // registers IInteractionBridge, IInteractionThreadStore (generic, shared by all channels)
            .AddChatInfrastructure() // registers IChatAgentInvoker, ChatService
            .AddFormsInfrastructure() // registers FormsService — consumed by workflow form nodes; NOT the legacy polling API
            .AddAgentTelemetryCore()
            .AddOpenTelemetryCompatibleAgentTelemetry()
            .AddAgentTraceCore()
            .AddDebugTraceProjection()
            .AddOrchestrationCore()
            .AddAgenticInfrastructure(builder.Configuration)
            .AddSingleton<IModuleCatalog, ModuleCatalog>();

        builder.Services.AddSingleton<IFeatureCatalog>(sp => new FeatureCatalog(sp.GetRequiredService<IModuleCatalog>(), sp.GetServices<IFeatureContributor>())).AddSingleton<IFeatureDiscoveryService, FeatureDiscoveryService>();

        // Load the modules
        var moduleLoader = new ModuleLoader();
        builder.Services.AddSingleton<IModuleLoader>(moduleLoader);
        moduleLoader.LoadFromConfiguration(builder.Services, builder.Configuration);
        StartupClock.Mark("modules registered");

        // Fabric layer — the crossing point for all entities: executable (agent/team/workflow,
        // resolved as IExecutable) and non-executable resources (DataTables today; future Env/
        // Memories/Secret/Scheduling resources join here too, not in AgentivityHost).
        builder.Services.AddFabric(builder.Configuration);

        builder.Services.AddAgentHost();

        if (openTelemetryEnabled)
        {
            builder
                .Services.AddOpenTelemetry()
                .ConfigureResource(resource => resource.AddService(openTelemetryServiceName))
                .WithTracing(tracing =>
                    tracing
                        .AddAspNetCoreInstrumentation()
                        .AddHttpClientInstrumentation()
                        .AddSource("Agentivity.Observability")
                        .AddOtlpExporter(options =>
                        {
                            options.Endpoint = new Uri(openTelemetryTracesEndpoint!);
                            options.Protocol = openTelemetryProtocol;
                            options.Headers = openTelemetryHeadersString;
                        })
                )
                .WithMetrics(metrics =>
                    metrics
                        .AddAspNetCoreInstrumentation()
                        .AddHttpClientInstrumentation()
                        .AddRuntimeInstrumentation()
                        .AddMeter("Agentivity.Observability")
                        .AddOtlpExporter(options =>
                        {
                            options.Endpoint = new Uri(openTelemetryMetricsEndpoint!);
                            options.Protocol = openTelemetryProtocol;
                            options.Headers = openTelemetryHeadersString;
                        })
                );
        }

        // Register plugins
        var pluginsDirectory = Agentivity.Infrastructure.Plugins.ServiceCollectionExtensions.ResolvePluginsDirectory(builder.Configuration, repoRoot);
        Log.Information("🔌 Loading plugins from: {PluginsDirectory}", pluginsDirectory);
        builder.Services.AddConfiguredWorkflowPlugins(
            builder.Configuration,
            repoRoot,
            plugin => Log.Information("✅ Registered plugin: {PluginName} v{Version} ({NodeCount} nodes)", plugin.Name, plugin.Version, plugin.GetNodeTypes().Count()),
            (directory, count) =>
            {
                if (count == 0)
                {
                    Log.Warning("⚠️ No plugins found in '{PluginsDirectory}'", directory);
                    return;
                }

                Log.Information("✅ Loaded {PluginCount} plugin(s) from '{PluginsDirectory}'", count, directory);
            }
        );

        // Agentic library disabled (e.g. the open-source edition): hide the steps that call an agent or a team of the library.
        // The step that calls a workflow stays, and so does the generic ai.node — it only needs the agent engine.
        if (!Agentivity.Infrastructure.Agentic.Features.AgenticCoreFeatures.IsLibraryEnabled(builder.Configuration))
        {
            var libraryNodeTypes = new HashSet<Type>
            {
                typeof(Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Agents.AgentCallNode),
                typeof(Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Agents.TeamNode),
            };
            foreach (var descriptor in builder.Services.Where(d => d.ImplementationType is not null && libraryNodeTypes.Contains(d.ImplementationType)).ToList())
            {
                builder.Services.Remove(descriptor);
            }
        }

        // Register unified run event bus (SSE streaming for workflows, agents, teams)
        builder.Services.AddRunEventBus();

        builder.Services.AddSingleton<Agentivity.Host.Executions.ExecutionService>();
        // What starts an execution from within the platform (a schedule), as the Studio starts one.
        builder.Services.AddSingleton<Agentivity.Infrastructure.Execution.IExecutionLauncher, Agentivity.Host.Executions.ExecutionLauncher>();
        builder.Services.AddSingleton<ExecutionRepository>();
        builder.Services.AddSingleton<Agentivity.Infrastructure.Repository.IRepository<Infrastructure.Execution.Executions.ExecutionContext, ExecutionRecord>>(sp => sp.GetRequiredService<ExecutionRepository>());
        builder.Services.AddSingleton<Agentivity.Host.Runs.RunsService>();

        // Execution persistence — the history of the workspace (before, flat JSON files under _cache/runs/executions/). Wrapped in
        // MetricsRecordingExecutionStore, the single choke point for "an execution just changed"
        // across every one of the ~10 call sites that mark active/paused/completed/failed — none
        // of them go through a repository, they all take IExecutionRecordStore directly.
        // In the database of the workspace (its history, IHistoryStore) where its module brings one; on disk otherwise (a test).
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(builder.Services, sp => new Agentivity.Infrastructure.Execution.History.HistoryTakeOver(sp.GetRequiredService<Agentivity.Infrastructure.Execution.History.IHistoryStore>(), sp.GetRequiredService<ILogger<Agentivity.Infrastructure.Execution.History.HistoryTakeOver>>(), sp.GetService<IConfiguration>()));
        builder.Services.AddSingleton<IExecutionMetricsStore>(sp => sp.GetService<Agentivity.Infrastructure.Execution.History.IHistoryStore>() is { } history
            ? new Agentivity.Infrastructure.Execution.History.HistoryExecutionMetricsStore(history, sp.GetRequiredService<Agentivity.Infrastructure.Execution.History.HistoryTakeOver>()) : new DiskExecutionMetricsStore());
        builder.Services.AddSingleton<IExecutionMetricsRecorder, ExecutionMetricsRecorder>();
        builder.Services.AddSingleton<IExecutionRecordStore>(sp => new MetricsRecordingExecutionStore(
            sp.GetService<Agentivity.Infrastructure.Execution.History.IHistoryStore>() is { } history
                ? new Agentivity.Infrastructure.Execution.History.HistoryExecutionRecordStore(history, sp.GetRequiredService<Agentivity.Infrastructure.Execution.History.HistoryTakeOver>()) : new DiskExecutionRecordStore(),
            sp.GetRequiredService<IExecutionMetricsRecorder>()
        ));

        // Register shared InteractionStore (used by workflows, agents, teams and chat).
        // Default path is defined in WaitingRunStorageOptions.StoragePath (_cache/runs/workflows).
        builder.Services.Configure<Infrastructure.Options.WaitingRunStorageOptions>(builder.Configuration.GetSection("SuspendedRuns"));
        // Register icon service
        builder.Services.AddSingleton<EmbeddedIconService>();

        // AG-UI widget bundle registry — platform-managed, registered at startup
        var widgetBundleRegistry = new AgUiWidgetBundleRegistry();
        foreach (var bundle in Agentivity.Host.AgUi.AgUiWidgetCatalog.AllBundles())
            widgetBundleRegistry.Register(bundle);
        builder.Services.AddSingleton<IAgUiWidgetBundleRegistry>(widgetBundleRegistry);

        // What the platform can do, discovered from the loaded nodes, widgets, team engine and agent engine
        builder.Services.AddCapabilityRegistry();

        // Configure workflow run retention
        builder.Services.Configure<Infrastructure.Options.WorkflowRunRetentionOptions>(builder.Configuration.GetSection("WorkflowRunRetention"));

        // Generic registry + durable-record eviction (all run types: workflow, agent, team)
        builder.Services.AddHostedService<Infrastructure.Execution.ExecutionCleanupService>();
        // What erases an execution with all it holds: the cleanup, and the deletion of a demo.
        builder.Services.AddSingleton<Infrastructure.Execution.ExecutionEraser>();
        // Startup run recovery: re-arm waiting runs, mark crash-orphaned runs Interrupted
        builder.Services.AddHostedService<Runs.RunRecoveryService>();
        // Stopping an execution, and the executions of an agent, a team or a workflow deleted.
        builder.Services.AddScoped<Executions.ExecutionClosing>();
        builder.Services.AddHostedService<Executions.DeletedEntityExecutions>();
        builder.Services.AddScoped<Agentivity.Infrastructure.Execution.ICallerQuestions, Agentic.CallerQuestions>();

        // Global exception handler — turns unhandled exceptions into ApiErrorResponse payloads
        // so endpoint handlers no longer need defensive try/catch (Exception) blocks.
        builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
        builder.Services.AddProblemDetails();

        builder.Services.AddEndpointsApiExplorer();
        // The OpenAPI document of the API a program calls, served by every edition (/api/v1/openapi.json).
        builder.Services.AddSwaggerGen(OpenApi.PublicApiDocument.Configure);

        // Which web pages may call the API (ApiCors).
        builder.Services.AddApiCors(builder.Configuration, builder.Environment.IsDevelopment());

        // Who makes each request; with sign-in, every route needs a caller unless it says why it is public.
        builder.Services.AddAgentivityCallers(builder.Configuration);
        // The webhooks that tell another system what the executions of a space do.
        Webhooks.WebhookEndpoints.AddOutboundWebhooks(builder.Services, builder.Configuration);
        builder.Services.AddSingleton<Agentivity.Infrastructure.Repository.IAssetUsageFinder, Agentivity.Host.Entities.AssetUsageFinder>();
        builder.Services.AddSingleton<Agentivity.Host.Identity.ExecutionStarters>();
        builder.Services.AddSingleton<Agentivity.Infrastructure.Identity.IExecutionStarters>(sp => sp.GetRequiredService<Agentivity.Host.Identity.ExecutionStarters>());
        builder.Services.AddSingleton<Agentivity.Infrastructure.Identity.IExecutionSpaces>(sp => sp.GetRequiredService<Agentivity.Host.Identity.ExecutionStarters>());
        builder.Services.AddSingleton<Agentivity.Infrastructure.Identity.IExecutionParticipants>(sp => sp.GetRequiredService<Agentivity.Host.Identity.ExecutionStarters>());
        // The links that open a file of the workspace for a time, without signing in (an e-mail, whoever approves).
        Agentivity.Host.Media.FileLinks.AddFileLinks(builder.Services, builder.Configuration);
        // The instance as an MCP server: its agents, teams and workflows as tools, for an AI assistant.
        builder.Services.AddAgentivityMcp();

        storeStub.Configure(builder.Services);

        StartupClock.Mark("services registered");
        _app = builder.Build();
        StartupClock.Mark("host built");

        // Build the node factory now, not at the first workflow: resolving it installs it where agent code looks nodes up
        // (NodeInstanceRegistry), and an agent can run before any workflow does.
        _ = _app.Services.GetRequiredService<INodeFactory>();
        StartupClock.Mark("node factory built");

        _app.UseApiCors();

        _app.UseExceptionHandler();

        _app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
                diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
                diagnosticContext.Set("RequestProtocol", httpContext.Request.Protocol);
                diagnosticContext.Set("RequestTraceIdentifier", httpContext.TraceIdentifier);

                var routeValues = httpContext.GetRouteData()?.Values;
                if (routeValues is null)
                {
                    return;
                }

                if (routeValues.TryGetValue("runId", out var runId) && runId is not null)
                {
                    diagnosticContext.Set("WorkflowRunId", runId);
                }

                if (routeValues.TryGetValue("workflowId", out var workflowId) && workflowId is not null)
                {
                    diagnosticContext.Set("WorkflowId", workflowId);
                }

                if (routeValues.TryGetValue("nodeId", out var nodeId) && nodeId is not null)
                {
                    diagnosticContext.Set("NodeId", nodeId);
                }
            };
        });

        _app.Lifetime.ApplicationStarted.Register(() => StartupClock.Mark("started, listening"));

        // The Studio's files are public (the page that asks to sign in is one of them); everything after needs a caller.
        MapStudio(_app);
        _app.UseAgentivityCallers();
        StartupClock.Mark("Studio and callers set");

        _app.MapWorkflowPluginCapabilities();
        if (Agentivity.Infrastructure.Agentic.Features.AgenticCoreFeatures.IsLibraryEnabled(_app.Configuration))
        {
            _app.MapAgenticLibraryApi();
            _app.MapAgentsApi();
            _app.MapTeamsApi();
        }
        else
        {
            Log.Information("Agentic library (agents/teams) is disabled by configuration (Features:AgenticLibrary:Enabled=false)");
        }
        StartupClock.Mark("agents and teams mapped");
        _app.MapIconsApi();
        _app.MapRunsApi();
        _app.MapRunMetricsApi();
        _app.MapExecutionsApi();
        _app.MapModuleCatalogEndpoints();
        _app.MapWorkflowsApi();
        _app.MapWorkflowNodeSessionsApi();
        _app.MapExecutableEntitiesApi();
        _app.MapDataTablesApi();
        _app.MapKnowledgeBasesApi();
        _app.MapRunInspectorApi();
        _app.MapUnifiedExecutionStreamApi();
        _app.MapWorkspaceChangesStreamApi();
        _app.MapAgUiWidgetBundleApi();
        _app.MapMetadataApi();
        _app.MapCapabilitiesApi();
        _app.MapCredentialsApi();
        _app.MapOAuthApi();
        _app.MapLlmConnectionsApi();
        StartupClock.Mark("workflows, runs and resources mapped");
        _app.MapTemplatesApi();
        _app.MapConfigsApi();
        _app.MapVoiceApi();
        _app.MapSettingsApi();
        _app.MapFileSettingsApi();
        Agentivity.Host.Experience.ExperienceEndpoints.MapExperienceApi(_app);
        _app.MapWorkspaceExportApi();
        _app.MapWorkspaceImportApi();
        _app.MapResourcesApi();
        StartupClock.Mark("settings, export and import mapped");
        _app.MapAgentivityMcp();
        OpenApi.PublicApiDocument.MapPublicApiDocument(_app);
        Webhooks.WebhookEndpoints.MapOutboundWebhooksApi(_app);
        StartupClock.Mark("MCP mapped");
        _app.MapUploadsApi();
        _app.MapFilesApi();
        StartupClock.Mark("uploads mapped");
        moduleLoader.RegisterLoadedModules(_app.Services.GetRequiredService<IModuleCatalog>());
        moduleLoader.MapEndpoints(_app);

        // Eagerly populate the object identity registry at startup (agents, teams, workflows)
        StartupClock.Mark("pipeline set");
        WarmUpObjectIdentityRegistryAsync(_app.Services).GetAwaiter().GetResult();
        StartupClock.Mark("registry of agents, teams and workflows warmed up");

        Log.Information("✅ Agentivity API started successfully");
    }

    /// <summary>What a request that matches no route gets from the Studio: its page, the same address again as a GET, or nothing.</summary>
    public enum StudioPageAnswer { None, Page, SeeOther, NotFound }

    /// <summary>
    /// A GET of a page of the Studio (no /api, no file extension) gets its page. A browser that opens a page with another method
    /// is sent to the same address as a GET (303): a POST on / (the one a browser sends after a check of a proxy in between) would
    /// otherwise answer the sign-in JSON instead of the Studio.
    /// </summary>
    /// <para>
    /// A file the Studio does not have (its own files were served before this) answers 404, not the sign-in it would reach next:
    /// a browser asks /favicon.ico on the pages that do not name an icon, and
    /// got a 401 written in the logs at each.
    /// </para>
    public static StudioPageAnswer StudioPageAnswerFor(string method, PathString path, string? accept, bool matchesARoute)
    {
        if (matchesARoute || path.StartsWithSegments("/api"))
            return StudioPageAnswer.None;
        if (Path.HasExtension(path.Value))
            return HttpMethods.IsGet(method) || HttpMethods.IsHead(method) ? StudioPageAnswer.NotFound : StudioPageAnswer.None;
        if (HttpMethods.IsGet(method))
            return StudioPageAnswer.Page;
        return HttpMethods.IsPost(method) && (accept ?? string.Empty).Contains("text/html", StringComparison.OrdinalIgnoreCase) ? StudioPageAnswer.SeeOther : StudioPageAnswer.None;
    }

    /// <summary>Where a page of the instance is: the Studio under /studio, the app of the image at the root anywhere else.</summary>
    public enum WebApp { Desk, Studio }

    /// <summary>
    /// The application a path opens: the Studio under /studio, the app of the image at the root anywhere else. The address decides,
    /// never who asks.
    /// </summary>
    public static WebApp AppOf(PathString path) => path.StartsWithSegments(StudioPath, StringComparison.OrdinalIgnoreCase) ? WebApp.Studio : WebApp.Desk;

    /// <summary>Where the Studio is served.</summary>
    public const string StudioPath = "/studio";

    /// <summary>Whether the event is the line Serilog writes for each request (UseSerilogRequestLogging), or a step of the start (<see cref="StartupClock"/>).</summary>
    public static bool IsRequestLine(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue(Serilog.Core.Constants.SourceContextPropertyName, out var source)
        && source is ScalarValue { Value: string name }
        && (string.Equals(name, RequestLoggingSource, StringComparison.Ordinal) || string.Equals(name, StartupClock.Source, StringComparison.Ordinal));

    // The source of those lines (the type is internal to Serilog.AspNetCore).
    private const string RequestLoggingSource = "Serilog.AspNetCore.RequestLoggingMiddleware";

    /// <summary>
    /// Serves the Studio (compiled Flutter web) from a <c>wwwroot</c> folder next to the binaries, when there is one: the Studio (its
    /// <c>studio</c> folder) under /studio, and another app of the image (its <c>desk</c> folder) at the root when it has one. The
    /// Docker images ship them there so one container offers the API and its apps; a checkout has no such folder, so nothing
    /// changes. Without an app at the root, the root leads to the Studio. Paths under /api keep answering 404 instead of a page.
    /// </summary>
    private static void MapStudio(WebApplication app)
    {
        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var studioRoot = Path.Combine(webRoot, "studio");
        if (!Directory.Exists(studioRoot))
        {
            return;
        }
        var deskRoot = Path.Combine(webRoot, "desk");

        // The Studio open in a browser stays at the version of the instance (a tab left open through an update reloads itself).
        if (StudioVersionCheck.Read(AppContext.BaseDirectory) is { } version)
        {
            app.UseStudioVersionCheck(version);
        }

        var studioFiles = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(studioRoot);
        var deskFiles = Directory.Exists(deskRoot) ? new Microsoft.Extensions.FileProviders.PhysicalFileProvider(deskRoot) : null;
        // The shaders of the Studio (Material ink effects) have an extension the server does not know: served as what they are, not
        // as the page, or every button that draws them stops answering a click.
        var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
        types.Mappings[".frag"] = "application/octet-stream";
        // None of the files of the Studio changes its name from one version to the next: the browser asks each time whether it
        // changed (a 304 when not), so an instance updated in place serves its new Studio on the next visit.
        void Serve(Microsoft.Extensions.FileProviders.IFileProvider files, string at) => app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = files,
            RequestPath = at,
            ContentTypeProvider = types,
            OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
        });
        Serve(studioFiles, StudioPath);
        if (deskFiles is not null)
            Serve(deskFiles, string.Empty);

        // The Studio routes itself in the browser: any other GET that matches no route gets its page. (Not an endpoint: a catch-all
        // endpoint would be picked before the static files get a chance to answer.) It is answered here, before sign-in is asked:
        // the page is the one that asks.
        var studioIndex = studioFiles.GetFileInfo("index.html");
        var deskIndex = deskFiles?.GetFileInfo("index.html");
        app.Use(async (context, next) =>
        {
            // Only a page gets it, never a file it does not have (a .js, a .json…): those answer 404, so that a browser drops what an
            // earlier Studio left (its service worker), instead of being given a page for a script.
            var answer = studioIndex.Exists ? StudioPageAnswerFor(context.Request.Method, context.Request.Path, context.Request.Headers.Accept.ToString(), context.GetEndpoint() is not null) : StudioPageAnswer.None;
            if (answer == StudioPageAnswer.Page)
            {
                var path = context.Request.Path;
                // The Studio is a folder: its files are found next to its page only when the address ends with a slash. And without an
                // app at the root, the root is the Studio's. The fragment (#/invitation/…) stays with the browser.
                var studio = AppOf(path) == WebApp.Studio;
                if ((studio && string.Equals(path.Value, StudioPath, StringComparison.OrdinalIgnoreCase)) || (!studio && deskIndex is not { Exists: true }))
                {
                    context.Response.StatusCode = StatusCodes.Status302Found;
                    context.Response.Headers.Location = $"{context.Request.PathBase}{StudioPath}/{context.Request.QueryString}";
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status200OK;
                context.Response.ContentType = "text/html";
                context.Response.Headers.CacheControl = "no-cache";
                await context.Response.SendFileAsync(studio ? studioIndex : deskIndex!);
                return;
            }

            if (answer == StudioPageAnswer.NotFound)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (answer == StudioPageAnswer.SeeOther)
            {
                context.Response.StatusCode = StatusCodes.Status303SeeOther;
                context.Response.Headers.Location = $"{context.Request.PathBase}{context.Request.Path}{context.Request.QueryString}";
                context.Response.Headers.CacheControl = "no-store";
                return;
            }

            await next();
        });
        Log.Information("Studio is served from {WebRoot}{Root}", webRoot, deskFiles is null ? string.Empty : ", an app at the root");
    }

    public Task StartAsync(CancellationToken ct = default) => _app.StartAsync(ct);

    public Task StopAsync(CancellationToken ct = default) => _app.StopAsync(ct);

    /// <summary>Runs the application until shutdown (equivalent to <c>WebApplication.RunAsync</c>).</summary>
    public Task RunAsync() => _app.RunAsync();

    public async ValueTask DisposeAsync() => await _app.DisposeAsync().ConfigureAwait(false);

    private static async Task WarmUpObjectIdentityRegistryAsync(IServiceProvider services)
    {
        try
        {
            var logger = services.GetRequiredService<ILogger<AgentivityHost>>();
            var agenticRepo = services.GetService<Infrastructure.Agentic.IAgenticRepository>();
            var workflowRepo = services.GetService<Infrastructure.Repository.Entities.IEntityRepository<WorkflowEntity>>();

            if (agenticRepo is not null)
            {
                await agenticRepo.ListAgentsAsync(cancellationToken: default).ConfigureAwait(false);
                await agenticRepo.ListTeamsAsync(cancellationToken: default).ConfigureAwait(false);
            }

            if (workflowRepo is not null)
            {
                await workflowRepo.ListAsync(cancellationToken: default).ConfigureAwait(false);
            }

            logger.LogInformation("✅ Object identity registry warmed up");
        }
        catch (Exception ex)
        {
            var logger = services.GetService<ILogger<AgentivityHost>>();
            logger?.LogWarning(ex, "⚠️ Failed to warm up object identity registry — registry will be populated lazily");
        }
    }
}
