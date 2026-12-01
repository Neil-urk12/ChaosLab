using Backend.Infrastructure.Identity;

namespace Backend.Features.Users;

public static class UserEndpoints
{
    public static void MapUserEndpoints(this IEndpointRouteBuilder api)
    {
        var users = api.MapGroup("/users").WithTags("Users").RequireAuthorization(AuthSetup.SuperAdminPolicy);
        users.MapGet("/", ListUsers.Handle);
        users.MapPost("/", CreateUser.Handle);
        users.MapPatch("/{id:guid}", UpdateUser.Handle);
        users.MapPost("/{id:guid}/password", ResetPassword.Handle);
        users.MapPut("/{id:guid}/disabled", SetUserDisabled.Handle);
        users.MapDelete("/{id:guid}", DeleteUser.Handle);
    }
}
