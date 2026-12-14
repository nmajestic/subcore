using Subcore.Core;

// Placeholder until the CLI skeleton (ENG-932) adds real commands.
if (args is ["--version"])
{
    Console.WriteLine(SubcoreVersion.Current);
    return 0;
}

Console.Error.WriteLine($"subcore {SubcoreVersion.Current}: no commands yet. Only --version works.");
return 1;
