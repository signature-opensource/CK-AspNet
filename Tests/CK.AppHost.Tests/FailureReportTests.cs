using CK.Core;
using NUnit.Framework;
using Shouldly;
using System.IO;

namespace CK.AppHost.Tests;

[TestFixture]
public class FailureReportTests
{
    [Test]
    public void the_warnings_and_errors_of_the_builder_monitor_are_written()
    {
        var monitor = CKomposableAppHost.CreateBuilderMonitor();
        monitor.Info( "Some information." );
        using( monitor.OpenInfo( "Instantiating the generated code." ) )
        {
            monitor.Error( "The reason of the failure." );
        }
        monitor.Warn( "A warning." );
        var w = new StringWriter();
        CKomposableAppHost.WriteBuilderWarnings( monitor, w );
        var text = w.ToString();
        text.ShouldContain( "The warnings and errors of the host's builder:" );
        text.ShouldContain( "The reason of the failure." );
        text.ShouldContain( "A warning." );
        text.ShouldNotContain( "Some information." );
    }

    [Test]
    public void nothing_is_written_when_the_initial_replay_is_over()
    {
        var monitor = CKomposableAppHost.CreateBuilderMonitor();
        monitor.Error( "Already handled." );
        monitor.Output.MaxInitialReplayCount = null;
        var w = new StringWriter();
        CKomposableAppHost.WriteBuilderWarnings( monitor, w );
        w.ToString().ShouldBeEmpty();
    }
}
