using CK.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;
using Shouldly;
using System.Collections.Generic;
using static CK.Testing.MonitorTestHelper;

namespace CK.AppHost.Tests;

[TestFixture]
public class CompiledConfigurationTests
{
    sealed class FakeMap( CompiledConfiguration c ) : ICKomposableMap
    {
        public CompiledConfiguration CompiledConfiguration => c;

        public void ConfigureHost( IHostApplicationBuilder builder ) { }
    }

    [Test]
    public void the_burnt_values_win_and_the_locked_values_are_ignored()
    {
        var map = new FakeMap( new CompiledConfiguration( [new( "Host:Delay", "12" ), new( "Host:Absent", null )], ["Parties:[*]:Address"] ) );
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection( new Dictionary<string, string?>
        {
            { "Host:Delay", "3712" },
            { "Host:Absent", "here" },
            { "Host:Other", "kept" },
            { "Parties:0:Address", "http://somewhere" }
        } );
        CKomposableAppHost.ApplyCompiledConfiguration( TestHelper.Monitor, configuration, map );
        configuration["Host:Delay"].ShouldBe( "12" );
        configuration["Host:Absent"].ShouldBeNull();
        configuration["Host:Other"].ShouldBe( "kept" );
        configuration["Parties:0:Address"].ShouldBeNull();
    }

    [Test]
    public void a_declaration_above_a_burnt_value_becomes_its_section()
    {
        // A client feature declared by "true" in the appsettings.json whose ProjectPath is burnt by the engine.
        var map = new FakeMap( new CompiledConfiguration( [new( "Local:PartyClient:App:TypeScript:ProjectPath", "Clients/App" )], [] ) );
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection( new Dictionary<string, string?>
        {
            { "Local:PartyClient:App:TypeScript", "true" },
            { "Local:PartyClient:App:NgApp", "true" }
        } );
        CKomposableAppHost.ApplyCompiledConfiguration( TestHelper.Monitor, configuration, map );
        configuration["Local:PartyClient:App:TypeScript"].ShouldBeNull();
        configuration["Local:PartyClient:App:TypeScript:ProjectPath"].ShouldBe( "Clients/App" );
        configuration["Local:PartyClient:App:NgApp"].ShouldBe( "true" );
        // A section can't have a value and children: the host copies its configuration into such sections.
        var copy = new MutableConfigurationSection( "Host" );
        copy.Add( configuration.AsEnumerable() );
        copy["Local:PartyClient:App:TypeScript:ProjectPath"].ShouldBe( "Clients/App" );
    }

    [Test]
    public void an_empty_compiled_configuration_changes_nothing()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection( new Dictionary<string, string?> { { "Host:Delay", "3712" } } );
        CKomposableAppHost.ApplyCompiledConfiguration( TestHelper.Monitor, configuration, new FakeMap( CompiledConfiguration.Empty ) );
        configuration["Host:Delay"].ShouldBe( "3712" );
    }

    [TestCase( "Sample/$Front/#Production", "Production" )]
    [TestCase( "Sample/$Front", null )]
    [TestCase( null, null )]
    public void the_burnt_environment_is_the_one_of_the_party( string? fullName, string? environment )
    {
        KeyValuePair<string, string?>[] values = fullName == null ? [] : [new( "AppIdentity:FullName", fullName )];
        CKomposableAppHost.GetBurntEnvironmentName( new FakeMap( new CompiledConfiguration( values, [] ) ) ).ShouldBe( environment );
    }
}
