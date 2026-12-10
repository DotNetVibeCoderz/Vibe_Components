using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace OilGas.TwinServer.Api;

/// <summary>
/// Small OpenAPI 3.1 document generated from the live endpoint table (paths, methods, parameters, summaries and the
/// required policy as <c>x-policy</c>). Microsoft.AspNetCore.OpenApi is a separate NuGet package, so this keeps the
/// API self-describing without new dependencies. Request/response schemas are named by their CLR type only.
/// </summary>
public static class OpenApiDocument
{
    public const string Path = "/openapi/v1.json";

    public static IEndpointRouteBuilder MapTwinOpenApi(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, (EndpointDataSource source) => Results.Text(Build(source).ToJsonString(new() { WriteIndented = true }), "application/json"))
            .AllowAnonymous().ExcludeFromDescription();
        return app;
    }

    public static JsonObject Build(EndpointDataSource source)
    {
        var paths = new JsonObject();
        foreach (var e in source.Endpoints.OfType<RouteEndpoint>().OrderBy(e => e.RoutePattern.RawText, StringComparer.Ordinal))
        {
            var raw = e.RoutePattern.RawText ?? "";
            if (!raw.StartsWith("/api", StringComparison.Ordinal) && !raw.StartsWith("api", StringComparison.Ordinal) && !raw.StartsWith("/health", StringComparison.Ordinal)) continue;
            var methods = e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
            var path = "/" + raw.TrimStart('/').TrimEnd('/');
            var item = paths[path] as JsonObject ?? new JsonObject();
            paths[path] = item;
            bool anonymous = e.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            var policies = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).Where(p => p is not null).Distinct().ToList();
            foreach (var m in methods)
            {
                var op = new JsonObject
                {
                    ["summary"] = e.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary ?? e.DisplayName,
                    ["tags"] = new JsonArray("TwinServer"),
                };
                var ps = new JsonArray();
                foreach (var p in e.RoutePattern.Parameters)
                    ps.Add(new JsonObject { ["name"] = p.Name, ["in"] = "path", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" } });
                if (ps.Count > 0) op["parameters"] = ps;
                if (!anonymous && policies.Count > 0)
                {
                    op["security"] = new JsonArray(new JsonObject { ["bearer"] = new JsonArray() });
                    op["x-policy"] = string.Join(",", policies);
                }
                op["responses"] = new JsonObject
                {
                    ["200"] = new JsonObject { ["description"] = "OK" },
                    ["401"] = new JsonObject { ["description"] = "Not authenticated" },
                    ["403"] = new JsonObject { ["description"] = "Role not sufficient" },
                };
                item[m.ToLowerInvariant()] = op;
            }
        }
        return new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject
            {
                ["title"] = "OilGas.Net TwinHub API",
                ["version"] = "v1",
                ["description"] = "Hosted multi-field digital twin. Roles: Viewer < Operator < Engineer < Admin (policies twin.view / twin.operate / twin.engineer / twin.admin). Made by Gravicode Studios, led by Kang Fadhil.",
            },
            ["paths"] = paths,
            ["components"] = new JsonObject
            {
                ["securitySchemes"] = new JsonObject
                {
                    ["bearer"] = new JsonObject { ["type"] = "http", ["scheme"] = "bearer", ["bearerFormat"] = "JWT (HS256) from POST /api/auth/token" },
                },
            },
        };
    }
}
