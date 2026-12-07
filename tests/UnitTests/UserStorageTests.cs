using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Shared.Domain;
using Shared.Infrastructure.Repository.Ram;
using WebApi.Controllers;
using WebApi.Models;

namespace UnitTests;

public class UserStorageTests
{
    [Test]
    public void RamUserRepository_RejectsDuplicateLoginWithDifferentUserId()
    {
        var repository = new RamUserRepository();
        var existingUser = CreateUser("existing-login");
        var duplicateLogin = CreateUser("existing-login");

        Assert.Multiple(() =>
        {
            Assert.That(repository.PostUser(existingUser), Is.True);
            Assert.That(repository.PostUser(duplicateLogin), Is.False);
            Assert.That(repository.GetUserByLogin("existing-login"), Is.SameAs(existingUser));
        });
    }

    [Test]
    public void RamSessionRepository_RejectsDuplicateSessionId_AndInvalidatesUnknownSession()
    {
        var repository = new RamSessionRepository();
        var owner = CreateUser("owner");
        var otherUser = CreateUser("other-user");

        Assert.Multiple(() =>
        {
            Assert.That(repository.PostSession("session-id", owner), Is.True);
            Assert.That(repository.PostSession("session-id", otherUser), Is.False);
            Assert.That(repository.GetUserBySessionId("session-id"), Is.SameAs(owner));
            Assert.That(repository.GetUserBySessionId("unknown-session"), Is.Null);
        });
    }

    [Test]
    public void RegisterAndLogin_CreatesValidSession_AndRejectsDuplicateRegistration()
    {
        var userRepository = new RamUserRepository();
        var sessionRepository = new RamSessionRepository();
        var controller = new UsersController(
            userRepository,
            sessionRepository,
            new PasswordHasher<User>());

        var registration = controller.RegisterUser(new CredentialsDto("registered-user", "password123"));
        var duplicateRegistration = controller.RegisterUser(new CredentialsDto("registered-user", "password123"));
        var login = controller.LoginUser(new CredentialsDto("registered-user", "password123"));
        var session = (login.Result as OkObjectResult)?.Value as SessionDto;
        var sessionUser = session is null ? null : sessionRepository.GetUserBySessionId(session.SessionId);

        Assert.Multiple(() =>
        {
            Assert.That(registration, Is.InstanceOf<CreatedAtActionResult>());
            Assert.That(duplicateRegistration, Is.InstanceOf<ConflictObjectResult>());
            Assert.That(login.Result, Is.InstanceOf<OkObjectResult>());
            Assert.That(session, Is.Not.Null);
            Assert.That(sessionUser?.Id, Is.EqualTo(userRepository.GetUserByLogin("registered-user")?.Id));
            Assert.That(sessionRepository.GetUserBySessionId(Guid.NewGuid().ToString()), Is.Null);
        });

        controller.Dispose();
    }

    private static User CreateUser(string login) =>
        new(login, Guid.NewGuid().ToString(), "password-hash", DateTime.UtcNow);
}
