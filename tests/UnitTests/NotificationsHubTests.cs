using Moq;
using Notifications;

namespace UnitTests;

public class NotificationsHubTests
{
    [Test]
    public void Hub_CanBeInstantiated()
    {
        var hub = new NotificationsHub();
        Assert.That(hub, Is.Not.Null);
    }
}
