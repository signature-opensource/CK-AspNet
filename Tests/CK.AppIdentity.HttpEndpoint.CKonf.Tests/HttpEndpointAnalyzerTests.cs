using CK.AppIdentity;
using CK.Core;
using CK.Setup;
using NUnit.Framework;
using Shouldly;
using System.Linq;
using static CK.Testing.MonitorTestHelper;

namespace CK.AppIdentity.HttpEndpoint.CKonf.Tests;

[TestFixture]
public class HttpEndpointAnalyzerTests
{
    // The plugin is found by the host in the folder of the tests, as the configurator does.
    static CKonfDrawing Draw( string json )
    {
        var config = new EngineConfiguration();
        config.FirstBinPath.Path = TestHelper.BinFolder;
        config.FirstBinPath.DiscoverAssembliesFromPath = true;
        var assemblies = CK.TypeCache.AssemblyCache.Run( TestHelper.Monitor, config );
        assemblies.Success.ShouldBeTrue();
        var host = CKonfHost.Create( TestHelper.Monitor, assemblies );
        var engine = new EngineConfiguration();
        engine.FirstBinPath.Path = TestHelper.BinFolder;
        var app = host.CreateApp( TestHelper.Monitor, "$App", ImmutableConfigurationSection.CreateFromJson( "Apps", "$App", "{}" ), engine ).ShouldNotBeNull();
        var section = ImmutableConfigurationSection.CreateFromJson( "AppContexts:Front:App:AppIdentity:Local", "HttpEndpoint", json );
        var report = host.Analyze( TestHelper.Monitor, new CKonfSection( section, typeof( HttpEndpointConfiguration ), null, app ) );
        report.Problems.ShouldBeEmpty();
        return report.Drawing.ShouldNotBeNull();
    }

    [Test]
    public void the_badge_is_the_default_URL()
    {
        var d = Draw( """{ "Urls": "http://localhost:5300" }""" );
        (d.Shape, d.Text).ShouldBe( (CKonfShape.Web, "http://localhost:5300") );
        d.Items.ShouldBeEmpty();

        d = Draw( """{ "Urls": [ "http://a; https://b", "https://c" ] }""" );
        d.Text.ShouldBe( "http://a" );
        d.Items.Select( i => i.Text ).ShouldBe( ["http://a", "https://b", "https://c"] );
    }

    [Test]
    public void the_URLs_may_be_the_ones_of_Kestrel()
    {
        const string endpoints = """ "Kestrel": { "Endpoints": { "Admin": { "Url": "https://admin" }, "Public": { "Url": "https://public" } } } """;
        Draw( $"{{ {endpoints} }}" ).Text.ShouldBe( "https://admin" );
        var d = Draw( $$"""{ {{endpoints}}, "DefaultEndpoint": "Public" }""" );
        d.Text.ShouldBe( "https://public" );
        d.Items.Select( i => (i.Text, i.Detail) ).ShouldBe( [("https://admin", "Admin"), ("https://public", "Public")] );
    }

    [Test]
    public void without_any_URL_an_option_provides_the_server()
    {
        Draw( """{ "InProcess": "true" }""" ).Text.ShouldBe( "HTTP" );
    }
}
