using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Repository.Ram;
using WebApi.Controllers;
using WebApi.Models;

namespace IntegrationTests;

public class WebApiIntegrationTests
{
    private TestWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    [SetUp]
    public void SetUp()
    {
        _factory = new TestWebApplicationFactory();
        _client = _factory.CreateClient();
    }

    [TearDown]
    public void TearDown()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Test]
    public async Task Login_AcceptsCorrectPassword_AndRejectsIncorrectPassword()
    {
        const string login = "integration-user";
        const string password = "password123";
        var registration = await _client.PostAsJsonAsync("/register", new { login, password });
        var incorrectLogin = await _client.PostAsJsonAsync(
            "/login",
            new { login, password = "incorrect-password" });
        var correctLogin = await _client.PostAsJsonAsync("/login", new { login, password });

        Assert.Multiple(() =>
        {
            Assert.That(registration.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(incorrectLogin.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(correctLogin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });

        var session = await correctLogin.Content.ReadFromJsonAsync<SessionDto>();
        Assert.That(session, Is.Not.Null);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session!.SessionId);
        var myTasks = await _client.GetAsync("/tasks");

        Assert.That(myTasks.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(_factory.Sessions.GetUserBySessionId(session.SessionId)?.Login, Is.EqualTo(login));
    }

    [Test]
    public async Task CreateTask_AcceptsPng_AndRejectsGif()
    {
        var sessionId = await RegisterAndLoginAsync("upload-user");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", sessionId);

        using var validImage = CreateUploadContent(PngBytes);
        var validUpload = await _client.PostAsync("/tasks", validImage);
        using var invalidImage = CreateUploadContent(Encoding.ASCII.GetBytes("GIF89a"));
        var invalidUpload = await _client.PostAsync("/tasks", invalidImage);

        Assert.Multiple(() =>
        {
            Assert.That(validUpload.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(invalidUpload.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(_factory.Tasks.Count, Is.EqualTo(1));
            Assert.That(_factory.Files.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task TaskAndResult_AreOnlyAvailableToTheirOwner()
    {
        var ownerSessionId = await RegisterAndLoginAsync("task-owner");
        var otherSessionId = await RegisterAndLoginAsync("other-user");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ownerSessionId);

        using var image = CreateUploadContent(PngBytes);
        var createResponse = await _client.PostAsync("/tasks", image);
        Assert.That(createResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var createdTask = await createResponse.Content.ReadFromJsonAsync<TasksController.TaskResponse>();
        Assert.That(createdTask, Is.Not.Null);
        _factory.Tasks.Complete(createdTask!.Id, "result-file-id");
        _factory.Files.Seed("result-file-id", PngBytes);

        var ownerTask = await _client.GetAsync($"/tasks/{createdTask.Id}");
        var ownerResult = await _client.GetAsync($"/tasks/{createdTask.Id}/result");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherSessionId);
        var otherUserTask = await _client.GetAsync($"/tasks/{createdTask.Id}");
        var otherUserResult = await _client.GetAsync($"/tasks/{createdTask.Id}/result");

        Assert.Multiple(() =>
        {
            Assert.That(ownerTask.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(ownerResult.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(otherUserTask.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(otherUserResult.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    private async Task<string> RegisterAndLoginAsync(string login)
    {
        const string password = "password123";
        var registration = await _client.PostAsJsonAsync("/register", new { login, password });
        Assert.That(registration.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        var response = await _client.PostAsJsonAsync("/login", new { login, password });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var session = await response.Content.ReadFromJsonAsync<SessionDto>();
        Assert.That(session, Is.Not.Null);
        return session!.SessionId;
    }

    private static MultipartFormDataContent CreateUploadContent(byte[] imageBytes)
    {
        var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(imageBytes), "file", "upload.png");
        content.Add(new StringContent("Negative"), "filter");
        content.Add(new StringContent("0"), "blurRadius");
        content.Add(new StringContent("anonymous"), "sessionId");
        return content;
    }

    private static readonly byte[] PngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADUlEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");

    private sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
    {
        public RamUserRepository Users { get; } = new();
        public RamSessionRepository Sessions { get; } = new();
        public InMemoryTaskRepository Tasks { get; } = new();
        public InMemoryFileStorage Files { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IUserRepository>();
                services.RemoveAll<ISessionRepository>();
                services.RemoveAll<ITaskRepository>();
                services.RemoveAll<IFileStorage>();
                services.RemoveAll<IPublishEndpoint>();
                services.RemoveAll<IHostedService>();
                services.AddSingleton<IUserRepository>(Users);
                services.AddSingleton<ISessionRepository>(Sessions);
                services.AddSingleton<ITaskRepository>(Tasks);
                services.AddSingleton<IFileStorage>(Files);

                var publishEndpoint = new Mock<IPublishEndpoint>();
                publishEndpoint
                    .Setup(endpoint => endpoint.Publish(It.IsAny<TaskCreated>(), It.IsAny<CancellationToken>()))
                    .Returns(Task.CompletedTask);
                services.AddSingleton(publishEndpoint.Object);
            });
        }
    }

    private sealed class InMemoryTaskRepository : ITaskRepository
    {
        private readonly ConcurrentDictionary<string, ImageTask> _tasks = new();

        public int Count => _tasks.Count;

        public Task<ImageTask> InsertAsync(ImageTask task, CancellationToken cancellationToken = default)
        {
            _tasks[task.Id] = task;
            return Task.FromResult(task);
        }

        public Task<ImageTask> FindByIdAsync(string id, CancellationToken cancellationToken = default)
        {
            _tasks.TryGetValue(id, out var task);
            return Task.FromResult(task!);
        }

        public Task UpdateAsync(ImageTask task, CancellationToken cancellationToken = default)
        {
            _tasks[task.Id] = task;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
        {
            _tasks.TryRemove(id, out _);
            return Task.CompletedTask;
        }

        public Task<PageList<ImageTask>> GetPageAsync(
            int pageNumber,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            return PageAsync(_tasks.Values, pageNumber, pageSize);
        }

        public Task<PageList<ImageTask>> GetPageByUserIdAsync(
            string userId,
            int pageNumber,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            return PageAsync(_tasks.Values.Where(task => task.UserId == userId), pageNumber, pageSize);
        }

        public Task<List<ImageTask>> GetStuckTasksAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new List<ImageTask>());
        }

        public Task<ImageTask?> TryAcquireLeaseAsync(string id, string owner, DateTime leaseUntil, CancellationToken cancellationToken = default)
        {
            if (_tasks.TryGetValue(id, out var task) &&
                task.Status != ImageTaskStatus.Completed &&
                task.Status != ImageTaskStatus.Failed &&
                task.LeaseUntil < DateTime.UtcNow)
            {
                task.Status = ImageTaskStatus.Processing;
                task.Attempts++;
                task.LeaseOwner = owner;
                task.LeaseUntil = leaseUntil;
                task.LastUpdated = DateTime.UtcNow;
                return Task.FromResult<ImageTask?>(task);
            }
            return Task.FromResult<ImageTask?>(null);
        }

        public Task<ImageTask?> TryReclaimStuckTaskAsync(string id, CancellationToken cancellationToken = default)
        {
            if (_tasks.TryGetValue(id, out var task) &&
                task.Status == ImageTaskStatus.Processing &&
                task.LeaseUntil < DateTime.UtcNow)
            {
                task.Status = ImageTaskStatus.Pending;
                task.LeaseOwner = string.Empty;
                task.LeaseUntil = default;
                task.LastUpdated = DateTime.UtcNow;
                return Task.FromResult<ImageTask?>(task);
            }
            return Task.FromResult<ImageTask?>(null);
        }

        public void Complete(string id, string resultFileId)
        {
            var task = _tasks[id];
            task.Status = ImageTaskStatus.Completed;
            task.ResultFileId = resultFileId;
        }

        private static Task<PageList<ImageTask>> PageAsync(
            IEnumerable<ImageTask> tasks,
            int pageNumber,
            int pageSize)
        {
            var allTasks = tasks.ToList();
            var page = allTasks.Skip((pageNumber - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(new PageList<ImageTask>(page, allTasks.Count, pageNumber, pageSize));
        }
    }

    private sealed class InMemoryFileStorage : IFileStorage
    {
        private readonly ConcurrentDictionary<string, byte[]> _files = new();

        public int Count => _files.Count;

        public async Task<string> SaveAsync(
            Stream stream,
            string fileName,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            await using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, cancellationToken);
            var fileId = Guid.NewGuid().ToString();
            _files[fileId] = memory.ToArray();
            return fileId;
        }

        public Task<Stream> GetAsync(string fileId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<Stream>(new MemoryStream(_files[fileId], writable: false));
        }

        public Task DeleteAsync(string fileId, CancellationToken cancellationToken = default)
        {
            _files.TryRemove(fileId, out _);
            return Task.CompletedTask;
        }

        public void Seed(string fileId, byte[] contents)
        {
            _files[fileId] = contents;
        }
    }
}
