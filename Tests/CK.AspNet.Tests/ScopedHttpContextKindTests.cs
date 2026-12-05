using CK.Core;
using CK.Setup;
using NUnit.Framework;
using Shouldly;
using static CK.Testing.MonitorTestHelper;

namespace CK.AspNet.Tests;

[TestFixture]
public class ScopedHttpContextKindTests
{
    public sealed class NoHttpService : ISingletonAutoService
    {
    }

    public sealed class HttpService : IScopedAutoService
    {
        public HttpService( ScopedHttpContext context ) { }
    }

    // The CK.AspNet assembly is loaded in this process but not in the registered types: an application without CK.AspNet
    // (an App that shares its Builder with a web one) must not have ScopedHttpContext in its endpoint services, else its
    // generated code references a type it cannot compile.
    [Test]
    public void ScopedHttpContext_is_an_endpoint_service_only_when_it_is_used()
    {
        var without = new StObjCollector();
        without.RegisterType( TestHelper.Monitor, typeof( NoHttpService ) );
        var r = without.GetResult( TestHelper.Monitor );
        r.HasFatalError.ShouldBeFalse();
        r.EndpointResult.ShouldNotBeNull().EndpointServices.Keys.ShouldNotContain( typeof( ScopedHttpContext ) );

        var with = new StObjCollector();
        with.RegisterType( TestHelper.Monitor, typeof( HttpService ) );
        r = with.GetResult( TestHelper.Monitor );
        r.HasFatalError.ShouldBeFalse();
        r.EndpointResult.ShouldNotBeNull().EndpointServices[typeof( ScopedHttpContext )]
            .ShouldBe( AutoServiceKind.IsContainerConfiguredService | AutoServiceKind.IsScoped );
    }
}
