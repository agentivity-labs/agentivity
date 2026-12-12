using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Workflows.Metadata;

namespace Agentivity.Infrastructure.Workflow.Catalog.Metadata;

/// <summary>
/// Registers all built-in orchestration node categories.
/// </summary>
public static class CatalogCategories
{
    public static void RegisterAll()
    {
        // Root categories
        Register("core", "Core", "Fundamental workflow blocks", NodeIconDef.Material(0xe87d, "#64748b"));
        Register("content", "Content", "Content creation", NodeIconDef.Material(0xe24d, "#8b5cf6"));
        Register("app", "Applications", "Third-party integrations", NodeIconDef.Material(0xe5c3, "#3b82f6"));
        Register("ai", "AI", "Artificial intelligence", NodeIconDef.Material(0xea35, "#5b55e8"));
        Register("communication", "Communication", "Messaging and communication workflow nodes", NodeIconDef.Material(0xe0be, "#06b6d4"));
        Register("interaction", "Interactions", "Human-in-the-loop workflow nodes and approvals", NodeIconDef.Material(0xe7f4, "#14b8a6"));

        // Core children
        Register("core.code", "Code", "Custom script nodes", NodeIconDef.Material(0xe86f, "#f7df1e"), "core");
        Register("core.display", "Display", "Nodes that render a value directly on the canvas", NodeIconDef.Material(0xe30a, "#22c55e"), "core");
        Register("core.control", "Control Flow", "Loops, conditions, branching", NodeIconDef.Material(0xe8d5, "#64748b"), "core");
        Register("core.data", "Data", "Data manipulation", NodeIconDef.Material(0xe1db, "#64748b"), "core");
        Register("core.file", "File", "File-related workflow nodes", NodeIconDef.Material(0xe24d, "#64748b"), "core");
        Register("core.image", "Image", "Steps that change an image on the server: crop, resize, text, logo", NodeIconDef.Material(0xe3f4, "#0ea5e9"), "core");
        Register("core.variablesstate", "Variables State", "Variable and workflow state management", NodeIconDef.Material(0xe86f, "#64748b"), "core");
        Register("core.workflow", "Workflow", "Sub-workflow orchestration", NodeIconDef.Material(0xe8f4, "#64748b"), "core");

        // Content children
        Register("content.layout", "Layout", "Layout manipulation", NodeIconDef.Material(0xe99b, "#ec4899"), "content");
        Register("content.layoutadapters", "Layout Adapters", "Layout format conversion nodes", NodeIconDef.Material(0xe8f4, "#8b5cf6"), "content");

        // App children
        Register("app.cms", "CMS", "Sites and the content they publish", NodeIconDef.Material(0xe80b, "#3b82f6"), "app");
        Register("app.cms.wordpress", "WordPress", "WordPress publishing", NodeIconDef.Material(0xe80b, "#3b82f6"), "app.cms");
        Register("app.messaging", "Messaging", "Messages between people: team chats, SMS, WhatsApp", NodeIconDef.Material(0xe2c3, "#3b82f6"), "app");
        Register("app.crm", "CRM", "Customer records and sales pipelines", NodeIconDef.Material(0xf051d, "#3b82f6"), "app");
        Register("app.notes", "Notes", "Pages, databases and shared notes", NodeIconDef.Material(0xe605, "#3b82f6"), "app");
        Register("app.spreadsheets", "Spreadsheets and databases", "Rows, cells and records in online spreadsheets, tables and databases", NodeIconDef.Material(0xe63a, "#3b82f6"), "app");
        Register("app.documents", "Documents", "Documents, presentations and whiteboards", NodeIconDef.Material(0xe0a2, "#3b82f6"), "app");
        Register("app.files", "Files", "Files and folders kept online", NodeIconDef.Material(0xe2a3, "#3b82f6"), "app");
        Register("app.forms", "Forms", "Forms and the answers people send", NodeIconDef.Material(0xe0a5, "#3b82f6"), "app");
        Register("app.tasks", "Tasks", "To-do lists and their tasks", NodeIconDef.Material(0xe646, "#3b82f6"), "app");
        Register("app.projects", "Projects", "Issues, cards and the work of a team", NodeIconDef.Material(0xf059c, "#3b82f6"), "app");
        Register("app.dev", "Development and operations", "Code, deployments, errors and incidents", NodeIconDef.Material(0xe176, "#3b82f6"), "app");
        Register("app.payments", "Payments", "Customers, payments and invoices", NodeIconDef.Material(0xe19f, "#3b82f6"), "app");
        Register("app.finance", "Accounting and banking", "The books, quotes, invoices and bank accounts of a business", NodeIconDef.Material(0xe040, "#3b82f6"), "app");
        Register("app.hr", "People and recruiting", "Employees, absences, candidates and their hiring", NodeIconDef.Material(0xe0c8, "#3b82f6"), "app");
        Register("app.email_marketing", "Email marketing", "Contacts, lists and emails sent to customers", NodeIconDef.Material(0xe3c3, "#3b82f6"), "app");
        Register("app.email", "Email sending", "Email an application sends, and what became of it", NodeIconDef.Material(0xe464, "#3b82f6"), "app");
        Register("app.calendar", "Calendars and bookings", "Events and meetings in shared calendars, and appointments people book", NodeIconDef.Material(0xe23e, "#3b82f6"), "app");
        Register("app.meetings", "Video meetings", "Meetings online, their recordings and transcripts", NodeIconDef.Material(0xe6a8, "#3b82f6"), "app");
        Register("app.support", "Customer support", "Tickets, conversations and the customers who ask", NodeIconDef.Material(0xe302, "#3b82f6"), "app");
        Register("app.ecommerce", "E-commerce", "Online stores and digital sales: orders, products, customers and subscriptions", NodeIconDef.Material(0xe59a, "#3b82f6"), "app");
        Register("app.analytics", "Product analytics", "Visits, events and the people behind them", NodeIconDef.Material(0xe347, "#3b82f6"), "app");
        Register("app.signature", "Signatures and proposals", "Documents, contracts and proposals sent to be signed", NodeIconDef.Material(0xf04f3, "#3b82f6"), "app");
        Register("app.social", "Social media", "Posts and videos on social networks, and what people say there", NodeIconDef.Material(0xe593, "#3b82f6"), "app");

        // AI children
        Register("ai.agents", "Agents", "Agent orchestration and execution", NodeIconDef.Material(0xea35, "#5b55e8"), "ai");
        Register("ai.knowledge", "Knowledge", "The Knowledge Bases an agent or an LLM Prompt searches", NodeIconDef.Material(0xe1db, "#5b55e8"), "ai");
        Register("ai.llm", "LLM", "Text generation and prompting nodes", NodeIconDef.Material(0xea35, "#5b55e8"), "ai");
        Register("ai.media", "Media", "Image and media generation nodes", NodeIconDef.Material(0xe3f4, "#5b55e8"), "ai");
        Register("ai.models", "Models", "LLM and image generation model resources", NodeIconDef.Material(0xe1b0, "#5b55e8"), "ai");
        Register("ai.vectorstore", "Vector Stores", "Texts kept with their vectors, found again by meaning", NodeIconDef.Material(0xe1db, "#5b55e8"), "ai");
        Register("ai.embeddings", "Embeddings", "Text-to-vector models — plug into the Embeddings port of a vector store or of a step that compares texts by meaning", NodeIconDef.Material(0xe1db, "#5b55e8"), "ai");
        Register("ai.rerank", "Rerank", "Re-order retrieved documents by true relevance after a vector store's initial retrieval", NodeIconDef.Material(0xe164, "#C0724D"), "ai");
        Register("ai.guardrails", "Guardrails", "Composable AI agent guardrail resources", NodeIconDef.Material(0xe14c, "#5b55e8"), "ai");
        Register("ai.policies", "Policies", "Composable AI agent policy resources", NodeIconDef.Material(0xe8b8, "#5b55e8"), "ai");
        Register("ai.sessions", "Sessions", "Persistent agent session resources", NodeIconDef.Material(0xe8b8, "#5b55e8"), "ai");
        Register("ai.tools", "Tools", "AI-callable tools and tool gateways", NodeIconDef.Material(0xe869, "#5b55e8"), "ai");
        Register("ai.tools.scrappers", "Scrappers", "AI tools for provider-based web scraping", NodeIconDef.Material(0xe894, "#5b55e8"), "ai.tools");
        Register("ai.tools.apps", "Applications", "Applications an agent can use", NodeIconDef.Material(0xe869, "#5b55e8"), "ai.tools");
        Register("ai.tools.search", "Search", "AI tools for provider-based web search", NodeIconDef.Material(0xe8b6, "#5b55e8"), "ai.tools");
        Register("ai.tools.utils", "Utils", "Small AI utility tools", NodeIconDef.Material(0xe8d5, "#5b55e8"), "ai.tools");
        Register("ai.tools.data", "Data", "AI tools that read and write Data Tables and Vector Stores", NodeIconDef.Material(0xe1db, "#5b55e8"), "ai.tools");
        Register("ai.tools.documents", "Documents", "AI tools that read documents (PDF, Word, text)", NodeIconDef.Material(0xe873, "#5b55e8"), "ai.tools");
        Register("ai.interactions", "Interactions", "Human-in-the-loop channels and interaction resources", NodeIconDef.Material(0xe7f4, "#5b55e8"), "ai");

        // SEO
        Register("seo", "SEO", "SEO analysis and optimization", NodeIconDef.Material(0xe8b8, "#0891b2"));

        // Web
        Register("web", "Web", "Web scraping and content extraction", NodeIconDef.Material(0xe894, "#10b981"));
        Register("web.scrappers", "Scrappers", "Web scraping resource nodes and providers", NodeIconDef.Material(0xe894, "#10b981"), "web");
        Register("web.search", "Search", "Web search nodes backed by external search providers", NodeIconDef.Material(0xe8b6, "#10b981"), "web");

        // Documents
        Register("documents", "Documents", "Read the text of documents (PDF, Word, text)", NodeIconDef.Material(0xe873, "#0ea5e9"));

        // Storage
        Register("storage", "Storage", "Key-value storage operations", NodeIconDef.Material(0xe1db, "#d97706"));

        NodeCategoryRegistry.Freeze();
    }

    // Only when missing: a category of that id already there (a plugin's, an earlier host of the same process) is kept as it is.
    private static void Register(string id, string name, string desc, NodeIconDef icon, string? parent = null)
    {
        if (!NodeCategoryRegistry.Exists(id))
            NodeCategoryRegistry.Register(new NodeCategory(id, name, desc, icon, parent));
    }
}
