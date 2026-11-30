using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace LessonRelay.Api;

public sealed class RuleViolation(int status, string message) : Exception(message)
{
    public int Status { get; } = status;

    public static RuleViolation Invalid(string message) => new(400, message);
    public static RuleViolation Forbidden() => new(403, "你没有权限操作此课节。");
    public static RuleViolation Missing(string resource) => new(404, $"找不到{resource}。");
    public static RuleViolation Conflict(string message) => new(409, message);
}

public sealed class ApiErrorFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is DraftConflict conflict)
        {
            var problem = new ProblemDetails { Status = 409, Title = conflict.Message };
            problem.Extensions["conflicts"] = conflict.Issues;
            context.Result = new ObjectResult(problem) { StatusCode = 409 };
            context.ExceptionHandled = true;
            return;
        }
        if (context.Exception is not RuleViolation error) return;
        context.Result = new ObjectResult(new ProblemDetails { Status = error.Status, Title = error.Message })
        {
            StatusCode = error.Status
        };
        context.ExceptionHandled = true;
    }
}
