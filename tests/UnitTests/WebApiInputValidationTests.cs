using System.ComponentModel.DataAnnotations;
using ImageMagick;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using WebApi.Controllers;
using WebApi.Models;

namespace UnitTests;

public class WebApiInputValidationTests
{
    [TestCase("ab", "password123")]
    [TestCase("user", "short")]
    [TestCase("", "password123")]
    [TestCase("user", "")]
    public void CredentialsDto_RejectsValuesOutsideConfiguredLimits(string login, string password)
    {
        var credentials = new CredentialsDto(login, password);
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(
            credentials,
            new ValidationContext(credentials),
            results,
            validateAllProperties: true);

        Assert.That(isValid, Is.False);
    }

    [Test]
    public void CredentialsDto_RejectsLoginLongerThanMaximum()
    {
        Assert.That(IsValid(new CredentialsDto(new string('a', 33), "password123")), Is.False);
    }

    [Test]
    public void CredentialsDto_RejectsPasswordLongerThanMaximum()
    {
        Assert.That(IsValid(new CredentialsDto("user", new string('p', 129))), Is.False);
    }

    [Test]
    public void CredentialsDto_AcceptsValuesAtLengthLimits()
    {
        var minimumCredentials = new CredentialsDto("abc", "12345678");
        var maximumCredentials = new CredentialsDto(new string('a', 32), new string('p', 128));

        Assert.Multiple(() =>
        {
            Assert.That(IsValid(minimumCredentials), Is.True);
            Assert.That(IsValid(maximumCredentials), Is.True);
        });
    }

    [Test]
    public async Task Create_RejectsFileWithUnsupportedSignature()
    {
        var fileStorage = new Mock<IFileStorage>();
        var controller = CreateController(fileStorage);
        var file = CreateFile([0x00, 0x01, 0x02]);

        var result = await controller.Create(file, "Negative", authorization: "Bearer session");

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        fileStorage.Verify(
            storage => storage.SaveAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestCase("jpeg", "image/jpeg")]
    [TestCase("png", "image/png")]
    [TestCase("webp", "image/webp")]
    public async Task Create_AcceptsSupportedImageSignatures(string format, string expectedContentType)
    {
        var fileStorage = new Mock<IFileStorage>();
        fileStorage
            .Setup(storage => storage.SaveAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                expectedContentType,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync("source-file-id");

        var taskRepository = new Mock<ITaskRepository>();
        taskRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns((ImageTask task, CancellationToken _) => Task.FromResult(task));
        var publishEndpoint = new Mock<MassTransit.IPublishEndpoint>();
        publishEndpoint
            .Setup(endpoint => endpoint.Publish(It.IsAny<TaskCreated>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var controller = CreateController(fileStorage, taskRepository, publishEndpoint);
        var result = await controller.Create(CreateFile(CreateEncodedImage(format)), "Negative");

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        fileStorage.Verify(
            storage => storage.SaveAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                expectedContentType,
                It.IsAny<CancellationToken>()),
            Times.Once);
        taskRepository.Verify(
            repository => repository.InsertAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task Create_AcceptsFileExactlyTenMebibytes()
    {
        var content = new byte[10 * 1024 * 1024];
        Array.Copy(GetImageSignature("png"), content, 8);
        var fileStorage = new Mock<IFileStorage>();
        fileStorage
            .Setup(storage => storage.SaveAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                "image/png",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync("source-file-id");
        var taskRepository = new Mock<ITaskRepository>();
        taskRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns((ImageTask task, CancellationToken _) => Task.FromResult(task));
        var publishEndpoint = new Mock<MassTransit.IPublishEndpoint>();
        publishEndpoint
            .Setup(endpoint => endpoint.Publish(It.IsAny<TaskCreated>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var controller = CreateController(fileStorage, taskRepository, publishEndpoint);

        var result = await controller.Create(CreateFile(content), "Negative");

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
    }

    [Test]
    public async Task Create_RejectsFileLargerThanTenMebibytes()
    {
        var controller = CreateController(new Mock<IFileStorage>());
        var file = CreateFile(new byte[10 * 1024 * 1024 + 1]);

        var result = await controller.Create(file, "Negative", authorization: "Bearer session");

        Assert.That(result.Result, Is.InstanceOf<ObjectResult>());
        Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status413PayloadTooLarge));
    }

    [Test]
    public async Task Create_RejectsUndefinedNumericFilter()
    {
        var controller = CreateController(new Mock<IFileStorage>());
        var pngHeader = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var file = CreateFile(pngHeader);

        var result = await controller.Create(file, "999", authorization: "Bearer session");

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    private static TasksController CreateController(
        Mock<IFileStorage> fileStorage,
        Mock<ITaskRepository>? taskRepository = null,
        Mock<MassTransit.IPublishEndpoint>? publishEndpoint = null)
    {
        var user = new User("test-user", Guid.NewGuid().ToString(), "hash", DateTime.UtcNow);
        var sessionRepository = new Mock<ISessionRepository>();
        sessionRepository
            .Setup(repository => repository.GetUserBySessionId("session"))
            .Returns(user);

        var controller = new TasksController(
            (taskRepository ?? new Mock<ITaskRepository>()).Object,
            fileStorage.Object,
            (publishEndpoint ?? new Mock<MassTransit.IPublishEndpoint>()).Object,
            sessionRepository.Object);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        };
        return controller;
    }

    private static byte[] GetImageSignature(string format) =>
        format switch
        {
            "jpeg" => [0xFF, 0xD8, 0xFF],
            "png" => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A],
            "webp" => [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50],
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported test image format.")
        };

    private static byte[] CreateEncodedImage(string format)
    {
        var magickFormat = format switch
        {
            "jpeg" => MagickFormat.Jpeg,
            "png" => MagickFormat.Png,
            "webp" => MagickFormat.WebP,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported test image format.")
        };
        using var image = new MagickImage(MagickColors.White, 2, 2);
        return image.ToByteArray(magickFormat);
    }

    private static bool IsValid(CredentialsDto credentials) =>
        Validator.TryValidateObject(
            credentials,
            new ValidationContext(credentials),
            new List<ValidationResult>(),
            validateAllProperties: true);

    private static FormFile CreateFile(byte[] contents)
    {
        var stream = new MemoryStream(contents);
        return new FormFile(stream, 0, contents.Length, "file", "upload.png")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png"
        };
    }
}
