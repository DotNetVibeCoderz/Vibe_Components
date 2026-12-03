namespace CivilEngineering.ClusterHost;

/// <summary>Hand-written OpenAPI 3.1 description of the cluster protocol, served at <c>/openapi.json</c>.</summary>
public static class OpenApi
{
    /// <summary>The document.</summary>
    public const string Document = """
        {
          "openapi": "3.1.0",
          "info": {
            "title": "CivilEngineering.Net cluster",
            "version": "1",
            "description": "Distributed simulation coordinator. Tenants authenticate with X-Api-Key; workers with X-Worker-Token. Made by Gravicode Studios, led by Kang Fadhil."
          },
          "components": {
            "securitySchemes": {
              "apiKey": { "type": "apiKey", "in": "header", "name": "X-Api-Key" },
              "workerToken": { "type": "apiKey", "in": "header", "name": "X-Worker-Token" }
            },
            "schemas": {
              "JobSubmission": { "type": "object", "required": ["jobType"], "properties": {
                "jobType": { "type": "string", "examples": ["structural-combinations", "flood-monte-carlo", "parameter-sweep"] },
                "payload": { "type": "object" }, "name": { "type": "string" }, "maxAttempts": { "type": "integer" } } },
              "JobInfo": { "type": "object", "properties": {
                "id": { "type": "string" }, "tenantId": { "type": "string" }, "name": { "type": "string" }, "jobType": { "type": "string" },
                "status": { "enum": ["Queued", "Running", "Succeeded", "Failed", "Cancelled"] },
                "totalTasks": { "type": "integer" }, "completedTasks": { "type": "integer" }, "runningTasks": { "type": "integer" },
                "failedAttempts": { "type": "integer" }, "progress": { "type": "number" },
                "createdAt": { "type": "string", "format": "date-time" }, "startedAt": { "type": "string", "format": "date-time" },
                "finishedAt": { "type": "string", "format": "date-time" }, "error": { "type": "string" } } },
              "JobResult": { "type": "object", "properties": {
                "jobId": { "type": "string" }, "status": { "type": "string" }, "result": {}, "error": { "type": "string" } } },
              "TaskLease": { "type": "object", "properties": {
                "taskId": { "type": "string" }, "jobId": { "type": "string" }, "tenantId": { "type": "string" }, "jobType": { "type": "string" },
                "index": { "type": "integer" }, "attempt": { "type": "integer" }, "input": {},
                "leaseExpiresAt": { "type": "string", "format": "date-time" }, "leaseSeconds": { "type": "number" } } },
              "Error": { "type": "object", "properties": { "error": { "type": "string" }, "message": { "type": "string" } } }
            }
          },
          "paths": {
            "/healthz": { "get": { "summary": "Liveness", "responses": { "200": { "description": "Alive" } } } },
            "/readyz": { "get": { "summary": "Readiness (a worker is ready once it reached the coordinator)", "responses": { "200": { "description": "Ready" }, "503": { "description": "Not ready" } } } },
            "/openapi.json": { "get": { "summary": "This document", "responses": { "200": { "description": "OpenAPI document" } } } },
            "/api/v1/job-types": { "get": { "summary": "Registered job types", "security": [{ "apiKey": [] }], "responses": { "200": { "description": "List of {name, description}" } } } },
            "/api/v1/jobs": {
              "post": { "summary": "Submit a job", "security": [{ "apiKey": [] }],
                "requestBody": { "required": true, "content": { "application/json": { "schema": { "$ref": "#/components/schemas/JobSubmission" } } } },
                "responses": { "202": { "description": "Accepted", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/JobInfo" } } } },
                  "400": { "description": "Invalid job" }, "401": { "description": "Bad API key" }, "429": { "description": "Tenant limit or quota exceeded" } } },
              "get": { "summary": "The caller's jobs", "security": [{ "apiKey": [] }], "responses": { "200": { "description": "Array of JobInfo" } } }
            },
            "/api/v1/jobs/{id}": {
              "get": { "summary": "Job status and progress", "security": [{ "apiKey": [] }], "responses": { "200": { "description": "JobInfo" }, "404": { "description": "Unknown job or another tenant's job" } } },
              "delete": { "summary": "Cancel a job", "security": [{ "apiKey": [] }], "responses": { "200": { "description": "JobInfo" }, "404": { "description": "Not found" } } }
            },
            "/api/v1/jobs/{id}/cancel": { "post": { "summary": "Cancel a job", "security": [{ "apiKey": [] }], "responses": { "200": { "description": "JobInfo" }, "404": { "description": "Not found" } } } },
            "/api/v1/jobs/{id}/result": { "get": { "summary": "Job result (null until succeeded)", "security": [{ "apiKey": [] }], "responses": { "200": { "description": "JobResult" }, "404": { "description": "Not found" } } } },
            "/api/v1/jobs/{id}/tasks": { "get": { "summary": "Tasks with inputs, attempts and results", "security": [{ "apiKey": [] }], "responses": { "200": { "description": "Array of TaskInfo" } } } },
            "/api/v1/worker/lease": { "post": { "summary": "Lease the next task", "security": [{ "workerToken": [] }],
              "requestBody": { "content": { "application/json": { "schema": { "type": "object", "properties": { "workerId": { "type": "string" }, "leaseSeconds": { "type": "number" } } } } } },
              "responses": { "200": { "description": "TaskLease" }, "204": { "description": "Nothing to do" } } } },
            "/api/v1/worker/tasks/{taskId}/heartbeat": { "post": { "summary": "Renew a lease; state Active, Lost or Cancelled", "security": [{ "workerToken": [] }], "responses": { "200": { "description": "{state, leaseExpiresAt}" } } } },
            "/api/v1/worker/tasks/{taskId}/complete": { "post": { "summary": "Report a result {workerId, result}", "security": [{ "workerToken": [] }], "responses": { "200": { "description": "{accepted}" } } } },
            "/api/v1/worker/tasks/{taskId}/fail": { "post": { "summary": "Report a failed attempt {workerId, error}", "security": [{ "workerToken": [] }], "responses": { "200": { "description": "{accepted}" } } } },
            "/api/v1/cluster/status": { "get": { "summary": "Cluster counters and live workers", "security": [{ "workerToken": [] }], "responses": { "200": { "description": "ClusterStatus" } } } }
          }
        }
        """;

    internal static Task WriteAsync(HttpContext ctx)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        return ctx.Response.WriteAsync(Document, ctx.RequestAborted);
    }
}
