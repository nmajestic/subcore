using MultiFixture.Core;
using NUnit.Framework;

namespace MultiFixture.Tests;

public class GreeterTests
{
    [Test]
    public void Greets_by_name()
    {
        Assert.That(new Greeter().Greet("colony"), Is.EqualTo("hello, colony"));
    }
}
