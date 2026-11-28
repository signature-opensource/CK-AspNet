using CK.Core;
using Microsoft.Extensions.Configuration;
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
        KeyValuePair<string, string?>[] values = fullName == null ? [] : [new( "CK-AppIdentity:FullName", fullName )];
        CKomposableAppHost.GetBurntEnvironmentName( new FakeMap( new CompiledConfiguration( values, [] ) ) ).ShouldBe( environment );
    }
}
