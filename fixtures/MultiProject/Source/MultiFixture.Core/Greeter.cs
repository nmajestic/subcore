using MultiFixture.Api;

namespace MultiFixture.Core;

public class Greeter : IGreeter
{
    public string Greet(string name)
    {
        return $"hello, {name}";
    }
}
