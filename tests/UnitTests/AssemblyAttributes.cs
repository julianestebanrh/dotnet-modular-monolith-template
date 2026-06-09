// Required to allow NSubstitute / Castle DynamicProxy to create proxies for types
// that are generic type arguments (e.g., ICommandHandler<TestCommand, TResult>)
// when TestCommand is a private nested record in a test class.
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("DynamicProxyGenAssembly2")]
