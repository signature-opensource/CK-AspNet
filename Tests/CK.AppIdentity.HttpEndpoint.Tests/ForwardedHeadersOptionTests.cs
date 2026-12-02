using CK.Core;
using CK.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;
using Shouldly;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace CK.AppIdentity.HttpEndpoint.Tests;

[TestFixture]
public class ForwardedHeadersOptionTests
{
    static IStObjMap _map = null!;
    static readonly HttpClient _client = new HttpClient();

    [OneTimeSetUp]
    public async Task BuildMapAsync()
    {
        var configuration = TestHelper.CreateDefaultEngineConfiguration();
        configuration.FirstBinPath.Path = TestHelper.BinFolder;
        configuration.FirstBinPath.Types.Add( typeof( AppIdentityConfiguration ),
                                              typeof( ApplicationIdentityService ),
                                              typeof( HttpEndpointFeatureDriver ),
                                              typeof( HttpEndpointHostRegistration ),
                                              typeof( PartyComponentOptionDirectory ),
                                              typeof( PartyComponentDirectory ),
                                              typeof( ForwardedHeadersOption ) );
        _map = (await configuration.RunSuccessfullyAsync()).LoadMap();
    }

    static IHost BuildHost( Action<Dictionary<string, string?>>? configure = null )
    {
        var b = Host.CreateApplicationBuilder( new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            EnvironmentName = "Production",
            ContentRootPath = TestHelper.TestProjectFolder
        } );
        var values = new Dictionary<string, string?>
        {
            ["AppIdentity:FullName"] = "Test/$Server/#Dev",
            ["AppIdentity:Local:HttpEndpoint"] = "true",
            ["AppIdentity:Local:HttpEndpoint:Urls"] = "http://127.0.0.1:0"
        };
        configure?.Invoke( values );
        b.Configuration.AddInMemoryCollection( values );
        b.AddApplicationIdentityServiceConfiguration();
        b.Services.AddScoped<IActivityMonitor, ActivityMonitor>();
        b.Services.AddScoped( sp => sp.GetRequiredService<IActivityMonitor>().ParallelLogger );
        b.ConfigureHttpEndpoint( web => web.AppendApplicationBuilder( a =>
        {
            // What the pipeline sees of the client.
            ((WebApplication)a).MapGet( "/client", ( HttpContext c ) => $"{c.Request.Scheme}://{c.Request.Host} {c.Connection.RemoteIpAddress}" );
        } ) );
        b.Services.AddStObjMap( TestHelper.Monitor, _map );
        return b.CKBuild();
    }

    static async Task<string> GetClientAsync( IHost host, CancellationToken cancel )
    {
        var address = host.Services.GetRequiredService<HttpEndpointFeatureDriver>().Endpoint!.Urls[0];
        using var request = new HttpRequestMessage( HttpMethod.Get, $"{address}/client" );
        request.Headers.Add( "X-Forwarded-Proto", "https" );
        request.Headers.Add( "X-Forwarded-Host", "public.example" );
        request.Headers.Add( "X-Forwarded-For", "203.0.113.7" );
        using var response = await _client.SendAsync( request, cancel );
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync( cancel );
    }

    [Test]
    [CancelAfter( 20000 )]
    public async Task the_headers_of_a_known_proxy_are_applied_Async( CancellationToken cancel )
    {
        using var host = BuildHost( c => c["AppIdentity:Local:HttpEndpoint:ForwardedHeaders:KnownProxies"] = "127.0.0.1" );
        await host.StartAsync( cancel );
        (await GetClientAsync( host, cancel )).ShouldBe( "https://public.example 203.0.113.7" );
        await host.StopAsync( cancel );
    }

    [Test]
    [CancelAfter( 20000 )]
    public async Task the_headers_of_a_known_network_are_applied_Async( CancellationToken cancel )
    {
        using var host = BuildHost( c => c["AppIdentity:Local:HttpEndpoint:ForwardedHeaders:KnownNetworks:0"] = "127.0.0.0/8" );
        await host.StartAsync( cancel );
        (await GetClientAsync( host, cancel )).ShouldBe( "https://public.example 203.0.113.7" );
        await host.StopAsync( cancel );
    }

    [TestCase( "NoOption" )]
    [TestCase( "OtherProxy" )]
    [CancelAfter( 20000 )]
    public async Task the_headers_are_ignored_without_the_option_or_from_an_unknown_proxy_Async( string mode, CancellationToken cancel )
    {
        using var host = BuildHost( c =>
        {
            if( mode == "OtherProxy" ) c["AppIdentity:Local:HttpEndpoint:ForwardedHeaders:KnownProxies"] = "10.0.0.12";
        } );
        await host.StartAsync( cancel );
        var client = await GetClientAsync( host, cancel );
        client.ShouldStartWith( "http://127.0.0.1:" );
        client.ShouldEndWith( " 127.0.0.1" );
        await host.StopAsync( cancel );
    }

    [TestCase( "true", "ForwardedHeaders' must have \"KnownProxies\" or \"KnownNetworks\": the proxies are never trusted by default." )]
    [TestCase( "NoProxy", "must have \"KnownProxies\" or \"KnownNetworks\": the proxies are never trusted by default." )]
    [TestCase( "InvalidProxy", "'not-an-ip' is not an IP address." )]
    [TestCase( "InvalidNetwork", "'10.0.0.0' is not a CIDR network" )]
    [TestCase( "InvalidHeaders", "Headers' is 'XForwardedNothing': a combination of XForwardedFor" )]
    [TestCase( "UnknownOptionKey", "Unknown key 'AppIdentity:Local:HttpEndpoint:ForwardedHeaders:Trust'" )]
    [TestCase( "UnknownEndpointKey", "Unknown key 'AppIdentity:Local:HttpEndpoint:Compression'" )]
    [CancelAfter( 20000 )]
    public async Task configuration_errors_fail_the_start_Async( string error, string expected, CancellationToken cancel )
    {
        const string p = "AppIdentity:Local:HttpEndpoint:";
        using var host = BuildHost( c =>
        {
            // Strict mode: a configuration problem fails the start (in the "#Dev" environment, it is a warning), with a store
            // that only the current user can write.
            c["AppIdentity:StrictConfigurationMode"] = "true";
            c["AppIdentity:StoreRootPath"] = System.IO.Path.Combine( System.IO.Path.GetTempPath(), "CK-AspNet-HttpEndpoint-Tests-Strict" );
            switch( error )
            {
                case "true": c[p + "ForwardedHeaders"] = "true"; break;
                case "NoProxy": c[p + "ForwardedHeaders:ForwardLimit"] = "2"; break;
                case "InvalidProxy": c[p + "ForwardedHeaders:KnownProxies"] = "127.0.0.1;not-an-ip"; break;
                case "InvalidNetwork": c[p + "ForwardedHeaders:KnownNetworks"] = "10.0.0.0"; break;
                case "InvalidHeaders":
                    c[p + "ForwardedHeaders:KnownProxies"] = "127.0.0.1";
                    c[p + "ForwardedHeaders:Headers"] = "XForwardedNothing";
                    break;
                case "UnknownOptionKey":
                    c[p + "ForwardedHeaders:KnownProxies"] = "127.0.0.1";
                    c[p + "ForwardedHeaders:Trust"] = "all";
                    break;
                case "UnknownEndpointKey": c[p + "Compression"] = "true"; break;
            }
        } );
        using var logs = new AllMonitorsTexts();
        await Should.ThrowAsync<Exception>( () => host.StartAsync( cancel ) );
        // An invalid configuration is an error of its model, before the option is created.
        (await logs.WaitForAsync( t => t.Contains( expected ) )).ShouldBeTrue( $"Expected: {expected}" );
    }
}
