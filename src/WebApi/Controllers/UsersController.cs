using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using WebApi.Models;

namespace WebApi.Controllers;

[Route("api/[controller]")]
[ApiController]
public class UsersController : Controller
{
    private readonly IPasswordHasher<User> _passwordHasher;

    public UsersController(
        IUserRepository userStorage,
        ISessionRepository sessionStorage,
        IPasswordHasher<User> passwordHasher)
    {
        UserStorage = userStorage;
        SessionStorage = sessionStorage;
        _passwordHasher = passwordHasher;
    }

    public IUserRepository UserStorage { get; }
    public ISessionRepository SessionStorage { get; }

    [HttpGet]
    public ActionResult<UserDto> GetUserBYId([FromQuery] string userId)
    {
        var user = UserStorage.GetUserById(userId);
        if (user == null) return NotFound();
        return Ok(new UserDto(user.Login, user.Id));
    }

    // [HttpGet()]
    // [Produces("application/json", "application/xml")]
    // public ActionResult<UserDto> GetUserByLogin([FromQuery] string login) // возможно уберу метод
    // {
    //     // прокидываю в слой бизнес логики в будущем и там валидирую
    //     // var user = UserStorage.GetUserById(userId);
    //     // if (user == null)
    //     //     return NotFound();
    //     
    //     var userDto = new UserDto(user.Login, "passwordBase");
    //     return Ok(userDto);
    // }

    [HttpPost("/register")]
    [Produces("application/json", "application/xml")]
    public ActionResult RegisterUser([FromBody] CredentialsDto dto)
    {
        var user = new User(dto.Login, Guid.NewGuid().ToString(), string.Empty, DateTime.UtcNow);
        var passwordHash = _passwordHasher.HashPassword(user, dto.Password);
        user = new User(user.Login, user.Id, passwordHash, user.CreatedAt);

        if (!UserStorage.PostUser(user))
            return Conflict(new { error = "Пользователь с таким логином уже существует." });
        return CreatedAtAction(
            nameof(GetUserBYId),
            new { userId = user.Id },
            new UserDto(user.Login, user.Id));
    }

    [HttpPost("/login")]
    [Produces("application/json", "application/xml")]
    public ActionResult<SessionDto> LoginUser([FromBody] CredentialsDto dto)
    {
        var user = UserStorage.GetUserByLogin(dto.Login);
        if (user == null) return BadRequest();
        var passwordVerification = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, dto.Password);
        if (passwordVerification == PasswordVerificationResult.Failed) return BadRequest();

        var sessionId = Guid.NewGuid().ToString();
        if (!SessionStorage.PostSession(sessionId, user))
            return BadRequest();
        return Ok(new SessionDto(sessionId));
    }
}