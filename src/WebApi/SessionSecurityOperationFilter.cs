using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;
using WebApi.Controllers;

namespace WebApi;

public class SessionSecurityOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var requiresSession = context.MethodInfo.Name is
            nameof(TasksController.Create) or
            nameof(TasksController.GetMyTasks) or
            nameof(TasksController.Get) or
            nameof(TasksController.GetResult);

        if (context.MethodInfo.DeclaringType != typeof(TasksController) || !requiresSession)
            return;

        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Session"
                }
            }] = Array.Empty<string>()
        });
    }
}
