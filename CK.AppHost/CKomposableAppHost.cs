using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace CK.Core;

/// <summary>
/// The bootstrap of a CKomposable application host: the same for every party. It mirrors the
/// <c>CK.Setup.CKomposableAppBuilder</c> (CK.AppBuilder) on the host side.
/// <para>
/// This helper should be used with the following conventions:
/// <list type="number">
///     <item>The application code is in a project named "XXX.App".</item>
///     <item>Its builder is an executable project named "XXX.Builder" that writes the generated code in the "XXX.Host".</item>
///     <item>
///     The application is the executable project "XXX.Host" that references this package and whose Program.cs is:
///     <code>
///     return CK.Core.CKomposableAppHost.Run( args );
///     </code>
///     </item>
/// </list>
/// </para>
/// <para>
/// The process can run as a Windows service or a systemd service: nothing to configure (when it doesn't run as a service,
/// the service support does nothing).
/// </para>
/// </summary>
public static class CKomposableAppHost
{
    /// <summary>
    /// Builds the host of the entry assembly and runs it until it stops, on the calling thread (the main thread of the
    /// process: a runner may need it, a desktop window on macOS for instance).
    /// See <see cref="Build(string[], Action{IActivityMonitor, HostApplicationBuilder, IStObjMap}?, string?, Assembly?)"/>.
    /// <para>
    /// The <see cref="IAppHostRunner"/> of the generated code, if any, runs the host (and configures its builder);
    /// otherwise the host runs until it stops.
    /// </para>
    /// <para>
    /// A failure (a missing secret, an invalid configuration, a port already in use...) never escapes: it is written on the
    /// standard error and logged, and the exit code of the process is 1. An unhandled exception would abort the process
    /// (a core dump on Linux, an error report on Windows) for an ordinary configuration error.
    /// </para>
    /// </summary>
    /// <param name="args">The command line arguments.</param>
    /// <returns>The exit code of the process: 0 on success, 1 on failure (or the one of the runner).</returns>
    public static int Run( string[] args )
    {
        IAppHostRunner? runner = null;
        ActivityMonitor? monitor = null;
        IHost host;
        try
        {
            var assembly = GetEntryAssembly();
            monitor = CreateBuilderMonitor();
            var map = LoadMap( assembly, monitor );
            runner = FindRunner( map );
            host = Build( args,
                          runner != null ? ( m, b, _ ) => runner.ConfigureHost( m, b ) : null,
                          null,
                          assembly,
                          monitor,
                          map );
        }
        catch( Exception ex )
        {
            ReportFailure( ex, monitor );
            if( runner != null )
            {
                try
                {
                    runner.OnBuildFailure( ex );
                }
                catch( Exception e )
                {
                    ReportFailure( e );
                }
            }
            return 1;
        }
        using( host )
        {
            try
            {
                if( runner != null ) return runner.Run( host );
                host.Run();
                return 0;
            }
            catch( Exception ex )
            {
                ReportFailure( ex );
                return 1;
            }
        }
    }

    /// <summary>
    /// Gets the <see cref="IAppHostRunner"/> of a map, null when it has none.
    /// </summary>
    /// <param name="map">The generated code.</param>
    /// <returns>The runner or null.</returns>
    internal static IAppHostRunner? FindRunner( IStObjMap map ) => map.StObjs.Obtain( typeof( IAppHostRunner ) ) as IAppHostRunner;

    static Assembly GetEntryAssembly() => Assembly.GetEntryAssembly()
                                          ?? Throw.InvalidOperationException<Assembly>( "No entry assembly: the assembly that contains the generated code must be specified." );

    // The monitor of the builder: its logs are replayed once the monitoring is configured.
    internal static ActivityMonitor CreateBuilderMonitor() => new ActivityMonitor( ActivityMonitorOptions.WithInitialReplay, nameof( IHostApplicationBuilder ) );

    static IStObjMap LoadMap( Assembly assembly, IActivityMonitor monitor )
        => StObjContextRoot.Load( assembly, monitor )
           ?? Throw.InvalidOperationException<IStObjMap>( $"Unable to load the generated code of '{assembly.GetName().Name}': build its Builder." );

    // The standard error always (the monitoring may not be configured yet, or already disposed with the host), and the
    // monitoring when it is still active. A failure before the monitoring is configured (the generated code can't be
    // loaded, for instance) loses the logs of the builder's monitor: its warnings and errors (the reason) are written
    // on the standard error.
    static void ReportFailure( Exception ex, ActivityMonitor? builderMonitor = null )
    {
        try
        {
            Console.Error.WriteLine( $"The host failed: {ex.Message}" );
            if( CK.Monitoring.GrandOutput.Default == null && builderMonitor != null )
            {
                WriteBuilderWarnings( builderMonitor, Console.Error );
            }
            Console.Error.WriteLine( ex );
            if( CK.Monitoring.GrandOutput.Default != null ) ActivityMonitor.StaticLogger.Fatal( "The host failed.", ex );
        }
        catch
        {
            // Nothing more can be done: the exit code says it.
        }
    }

    /// <summary>
    /// Writes the warnings and errors that the builder's monitor keeps for its initial replay (when the monitoring is not
    /// configured, nothing else reads them).
    /// </summary>
    /// <param name="builderMonitor">The monitor of the builder (see <see cref="CreateBuilderMonitor"/>).</param>
    /// <param name="w">The target writer.</param>
    internal static void WriteBuilderWarnings( ActivityMonitor builderMonitor, System.IO.TextWriter w )
    {
        if( builderMonitor.Output.MaxInitialReplayCount == null ) return;
        w.WriteLine( "The warnings and errors of the host's builder:" );
        var warnings = new LogClamper( new LogFilter( LogLevelFilter.Warn, LogLevelFilter.Warn ), true );
        var client = builderMonitor.Output.RegisterClient( new ActivityMonitorTextWriterClient( w.Write, warnings ),
                                                           out _,
                                                           replayInitialLogs: true );
        builderMonitor.Output.UnregisterClient( client );
    }

    /// <summary>
    /// Builds the host, not started: <see cref="Run(string[])"/> uses it, and the tests use it to start and stop the host
    /// themselves.
    /// </summary>
    /// <param name="args">The command line arguments.</param>
    /// <param name="configure">
    /// Optional configuration of the builder or the <see cref="IStObjMap"/>, called right after the creation of the builder and the
    /// successful load of the map (before the monitoring and the application identity are configured). Tests use this to override the configuration,
    /// real hosts can use it to handle <see cref="IHostApplicationBuilder.Configuration"/> the way they want (typically configuring properties
    /// of the map's real objects).
    /// </param>
    /// <param name="contentRoot">
    /// Optional content root (where the appsettings.json and the Clients are). Defaults to the current directory, or to the
    /// folder of the executable when the process runs as a Windows service (it starts in "C:\Windows\System32").
    /// </param>
    /// <param name="assembly">
    /// Optional assembly that contains the generated code. Defaults to the entry assembly: a test (whose entry assembly is
    /// the test runner) passes the host's assembly.
    /// </param>
    /// <returns>The host, not started.</returns>
    public static IHost Build( string[] args,
                               Action<IActivityMonitor,HostApplicationBuilder, IStObjMap>? configure = null,
                               string? contentRoot = null,
                               Assembly? assembly = null )
    {
        assembly ??= GetEntryAssembly();
        // The generated code is loaded first: a host built for a deployment has the environment of its party (its burnt
        // full name), that is the environment of the host when nothing else gives one.
        var monitor = CreateBuilderMonitor();
        return Build( args, configure, contentRoot, assembly, monitor, LoadMap( assembly, monitor ) );
    }

    static IHost Build( string[] args,
                        Action<IActivityMonitor, HostApplicationBuilder, IStObjMap>? configure,
                        string? contentRoot,
                        Assembly assembly,
                        ActivityMonitor monitor,
                        IStObjMap map )
    {
        // A Windows service starts in "C:\Windows\System32"; a published host may be started from anywhere: their content
        // root is their folder (unless the process gives one).
        contentRoot ??= WindowsServiceHelpers.IsWindowsService() || (IsPublished() && !HasContentRoot( args ))
                            ? AppContext.BaseDirectory
                            : null;
        var settings = new HostApplicationBuilderSettings { Args = args, ContentRootPath = contentRoot };
        var burntEnvironment = map.EnvironmentName;
        if( burntEnvironment != null && !HasEnvironmentName( args ) )
        {
            settings.EnvironmentName = burntEnvironment;
            monitor.Info( $"The environment of the host is the one set by its build: '{burntEnvironment}'." );
        }
        var builder = Host.CreateApplicationBuilder( settings );
        ((IHostApplicationBuilder)builder).Properties[typeof( IActivityMonitor )] = monitor;
        if( IsPublished() ) LogPublished( monitor, assembly );
        // The secrets of the development: the "#Dev/Secrets.json" of the solution (where the "#Dev/Store" is), and the
        // development defaults of the handles.
        var isDevSolution = builder.Environment.IsDevelopment() && !LocalDevSolution.SolutionFolder.IsEmptyPath;
        if( isDevSolution )
        {
            AddSecretsFile( monitor, builder.Configuration, LocalDevSolution.SolutionFolder.AppendPart( "#Dev" ).AppendPart( ConfigurationSecret.DevFileName ) );
        }
        // The secrets given as files: the credentials of a systemd service, a mounted secret volume. Before the configure
        // action: a vault it adds wins.
        AddSecretsDirectories( monitor, builder.Configuration, Environment.GetEnvironmentVariable );

        configure?.Invoke( monitor, builder, map );

        // The values burnt by the build win over every other source (they are not part of the deployed configuration).
        // Before the fleet resolution: a burnt value of a template is resolved for the instance.
        ApplyCompiledConfiguration( monitor, builder.Configuration, map );

        // A fleet: the instance is chosen before anything reads the configuration.
        ApplyInstance( monitor, builder.Configuration, assembly );

        // The secrets last: a handle may be a value of the instance (a secret of the Compile level is burnt by its value).
        ApplySecrets( monitor, builder.Configuration, useDevDefaults: isDevSolution );

        // Both do nothing when the process doesn't run as a service.
        builder.Services.AddWindowsService();
        builder.Services.AddSystemd();

        builder.UseCKMonitoring();
        // The monitor of the work outside the requests (the requests of the HttpEndpoints have the one of their ScopedHttpContext).
        builder.Services.AddScoped<IActivityMonitor, ActivityMonitor>();
        builder.Services.AddScoped( sp => sp.GetRequiredService<IActivityMonitor>().ParallelLogger );
        builder.Services.AddStObjMap( monitor, map );
        // The calls generated by the engines of the packages (the core identity of the host by CK.AppIdentity).
        map.ConfigureHost( builder );
        return builder.CKBuild();
    }

    /// <summary>
    /// The file of a published host, next to its executable (written by the publication: the build targets of this
    /// package): its content root is its folder. It holds the effective properties of the publication ("Publish") and,
    /// for a host built for a deployment (CK.AppDeployment), its version and its deployment ("Deployment": the manifest).
    /// </summary>
    public const string PublishedFileName = "CK.AppHost.Published.json";

    static bool IsPublished() => File.Exists( Path.Combine( AppContext.BaseDirectory, PublishedFileName ) );

    // The start line of a published host: its version (its InformationalVersion) and its deployment, if any.
    static void LogPublished( IActivityMonitor monitor, Assembly assembly )
    {
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        string? deployment = null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse( File.ReadAllText( Path.Combine( AppContext.BaseDirectory, PublishedFileName ) ) );
            if( doc.RootElement.TryGetProperty( "Deployment", out var d )
                && d.ValueKind == System.Text.Json.JsonValueKind.Object
                && d.TryGetProperty( "Deployment", out var n ) )
            {
                deployment = n.GetString();
            }
        }
        catch( Exception ex )
        {
            monitor.Warn( $"Unable to read '{PublishedFileName}'.", ex );
        }
        monitor.Info( deployment != null
                        ? $"Published host '{assembly.GetName().Name}' {version}, deployment '{deployment}'."
                        : $"Published host '{assembly.GetName().Name}' {version}." );
    }

    /// <summary>
    /// Whether the content root of the host is given by its process: the command line ("--contentRoot") or the
    /// environment variables of .NET ("DOTNET_CONTENTROOT", "ASPNETCORE_CONTENTROOT").
    /// </summary>
    internal static bool HasContentRoot( string[] args )
    {
        return !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "DOTNET_CONTENTROOT" ) )
               || !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "ASPNETCORE_CONTENTROOT" ) )
               || args.Any( a => a.TrimStart( '-', '/' ).StartsWith( HostDefaults.ContentRootKey, StringComparison.OrdinalIgnoreCase ) );
    }

    /// <summary>
    /// Whether the environment of the host is given by its process: the command line ("--environment") or the environment
    /// variables of .NET ("DOTNET_ENVIRONMENT", "ASPNETCORE_ENVIRONMENT"). It wins over the burnt one.
    /// </summary>
    internal static bool HasEnvironmentName( string[] args )
    {
        return !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "DOTNET_ENVIRONMENT" ) )
               || !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "ASPNETCORE_ENVIRONMENT" ) )
               || args.Any( a => a.TrimStart( '-', '/' ).StartsWith( HostDefaults.EnvironmentKey, StringComparison.OrdinalIgnoreCase ) );
    }

    /// <summary>
    /// The values that the build burnt in the generated code (<see cref="ICKomposableMap.CompiledConfiguration"/>: the values
    /// restricted to the Compile level by a "$LOCK" or a package) are added as the last source: nothing outside the build
    /// changes them. A value of the other sources that differs from a burnt one, or that a lock covers without being burnt,
    /// is ignored with a warning (the deployed configuration lags behind the build). A declaration (<c>"true"</c>) above
    /// a burnt value becomes the section of the burnt values (a section can't have a value and children). The values are
    /// never logged (a connection string is a secret).
    /// </summary>
    internal static void ApplyCompiledConfiguration( IActivityMonitor monitor, ConfigurationManager configuration, ICKomposableMap map )
    {
        var compiled = map.CompiledConfiguration;
        if( compiled.IsEmpty ) return;
        var burnt = new Dictionary<string, string?>( compiled.Values, StringComparer.OrdinalIgnoreCase );
        foreach( var (path, value) in compiled.Values )
        {
            var actual = configuration[path];
            if( actual != null && actual != value )
            {
                monitor.Warn( $"The configuration value '{path}' is compile time here: the configured value is ignored (rebuild to change it)." );
            }
        }
        foreach( var (path, value) in configuration.AsEnumerable() )
        {
            if( value == null || burnt.ContainsKey( path ) || !compiled.IsLocked( path ) ) continue;
            monitor.Warn( $"The configuration value '{path}' is locked by the build: it is ignored." );
            burnt[path] = null;
        }
        // A configured value above a burnt value: a section can't have a value and children. A declaration ("true":
        // a client feature declared without its section, whose keys the engine burns) becomes the section of the
        // burnt values; any other value is ignored with a warning (the burnt values win).
        foreach( var (path, value) in compiled.Values )
        {
            if( value == null ) continue;
            for( int i = path.LastIndexOf( ':' ); i > 0; i = path.LastIndexOf( ':', i - 1 ) )
            {
                var parent = path[..i];
                if( burnt.ContainsKey( parent ) ) continue;
                var configured = configuration[parent];
                if( configured == null ) continue;
                if( !configured.Equals( "true", StringComparison.OrdinalIgnoreCase ) )
                {
                    monitor.Warn( $"The configuration value '{parent}' is above the compile time value '{path}': it is ignored." );
                }
                burnt[parent] = null;
            }
        }
        configuration.AddInMemoryCollection( burnt );
        monitor.Info( $"{compiled.Values.Count} compile time configuration value(s) applied." );
    }

    /// <summary>
    /// Adds a file of secrets (<see cref="ConfigurationSecret.TryReadFile"/>: its root is the content of the "Secrets"
    /// section) as a configuration source. A missing file adds nothing, an invalid one throws.
    /// </summary>
    internal static void AddSecretsFile( IActivityMonitor monitor, ConfigurationManager configuration, NormalizedPath file )
    {
        if( !ConfigurationSecret.TryReadFile( file, out var secrets, out var error ) ) Throw.InvalidOperationException( error );
        if( secrets.Count == 0 ) return;
        configuration.AddInMemoryCollection( secrets.Select( kv => new KeyValuePair<string, string?>( $"{ConfigurationSecret.SectionName}:{kv.Key}", kv.Value ) ) );
        monitor.Info( $"{secrets.Count} secret(s) read from '{file}'." );
    }

    /// <summary>
    /// The environment variable that systemd sets for a service that declares credentials (<c>LoadCredential=</c>,
    /// <c>LoadCredentialEncrypted=</c>, <c>SetCredential=</c>): the folder of its decrypted credentials, one file each.
    /// See <see cref="AddSecretsDirectories"/>.
    /// </summary>
    public const string CredentialsDirectoryVariable = "CREDENTIALS_DIRECTORY";

    /// <summary>
    /// The environment variable that names a folder of secrets, one file each (a mounted secret volume of a container).
    /// See <see cref="AddSecretsDirectories"/>.
    /// </summary>
    public const string SecretsDirectoryVariable = "CK_SECRETS_DIRECTORY";

    /// <summary>
    /// Adds the folders of secrets named by the environment variables <see cref="CredentialsDirectoryVariable"/> (systemd)
    /// and <see cref="SecretsDirectoryVariable"/>, in this order (the second wins). See <see cref="AddSecretsDirectory"/>.
    /// </summary>
    internal static void AddSecretsDirectories( IActivityMonitor monitor, ConfigurationManager configuration, Func<string, string?> getEnvironmentVariable )
    {
        foreach( var variable in new[] { CredentialsDirectoryVariable, SecretsDirectoryVariable } )
        {
            var folder = getEnvironmentVariable( variable );
            if( !string.IsNullOrWhiteSpace( folder ) ) AddSecretsDirectory( monitor, configuration, folder, variable );
        }
    }

    /// <summary>
    /// Adds a folder of secrets as a configuration source (<see cref="ConfigurationSecret.TryReadDirectory"/>: a file per
    /// secret, "__" separating the segments of its name). A missing folder, an invalid name, an empty value throw. The
    /// names are logged, never the values.
    /// </summary>
    internal static void AddSecretsDirectory( IActivityMonitor monitor, ConfigurationManager configuration, string folder, string source )
    {
        if( !ConfigurationSecret.TryReadDirectory( folder, out var read, out var error ) ) Throw.InvalidOperationException( $"{error} ({source})" );
        if( read.Count == 0 ) return;
        var names = read.Keys.Order( StringComparer.Ordinal ).ToList();
        configuration.AddInMemoryCollection( names.Select( n => new KeyValuePair<string, string?>( $"{ConfigurationSecret.SectionName}:{n}", read[n] ) ) );
        monitor.Info( $"{names.Count} secret(s) read from '{folder}' ({source}): '{names.Concatenate( "', '" )}'." );
    }

    /// <summary>
    /// Resolves the secret handles (<c>{ "$SECRET": "&lt;Name&gt;" }</c>, see <see cref="ConfigurationSecret"/>): the value of
    /// "&lt;path&gt;:$SECRET" is the name of a secret whose value, the configuration key "Secrets:&lt;Name&gt;" (an environment
    /// variable "Secrets__Name", a vault added by the configure action, the "#Dev/Secrets.json" of the solution in
    /// development), becomes the value of "&lt;path&gt;" through a last configuration source. A missing secret throws (all the
    /// missing names at once), except for an optional handle (<c>{ "$SECRET?": "&lt;Name&gt;" }</c>): "&lt;path&gt;" stays
    /// absent (the missing optional names are logged). The values are never logged.
    /// In development (where "#Dev/Secrets.json" is read), a missing secret whose handle has a development default
    /// (<c>{ "$SECRET": "&lt;Name&gt;", "$DEV_DEFAULT": "&lt;value&gt;" }</c>) takes it: the lowest priority.
    /// </summary>
    /// <param name="monitor">The monitor to use.</param>
    /// <param name="configuration">The configuration.</param>
    /// <param name="useDevDefaults">Whether the development defaults of the handles are used.</param>
    internal static void ApplySecrets( IActivityMonitor monitor, ConfigurationManager configuration, bool useDevDefaults = false )
    {
        List<KeyValuePair<string, string?>>? resolved = null;
        SortedSet<string>? missing = null;
        SortedSet<string>? missingOptional = null;
        SortedSet<string>? defaulted = null;
        // In the order of the paths: the reported spelling of a name doesn't depend on the order of the sources.
        foreach( var (path, name) in configuration.AsEnumerable().OrderBy( kv => kv.Key, StringComparer.Ordinal ) )
        {
            if( name == null || !ConfigurationSecret.IsHandlePath( path, out var valuePath, out var isOptional ) ) continue;
            if( !ConfigurationSecret.IsValidName( name ) )
            {
                Throw.InvalidOperationException( $"Invalid secret name '{name}' at '{path}': a name is made of segments separated by ':' made of letters, digits, '_' and '-'." );
            }
            var value = configuration[$"{ConfigurationSecret.SectionName}:{name}"];
            if( value == null && useDevDefaults && configuration[$"{valuePath}:{ConfigurationSecret.DevDefaultKey}"] is string devDefault )
            {
                value = devDefault;
                (defaulted ??= new SortedSet<string>( StringComparer.OrdinalIgnoreCase )).Add( name );
            }
            if( value == null ) (isOptional ? missingOptional ??= new SortedSet<string>( StringComparer.OrdinalIgnoreCase ) : missing ??= new SortedSet<string>( StringComparer.OrdinalIgnoreCase )).Add( name );
            else (resolved ??= new List<KeyValuePair<string, string?>>()).Add( new KeyValuePair<string, string?>( valuePath, value ) );
        }
        if( missing != null )
        {
            Throw.InvalidOperationException( $"Missing secret(s) '{missing.Concatenate( "', '" )}': the value of a secret is the configuration key \"{ConfigurationSecret.SectionName}:<Name>\" (an environment variable \"{ConfigurationSecret.SectionName}__Name\", a file of {CredentialsDirectoryVariable} or {SecretsDirectoryVariable}, a vault, or \"#Dev/{ConfigurationSecret.DevFileName}\" in development)." );
        }
        if( missingOptional != null )
        {
            monitor.Info( $"Optional secret(s) '{missingOptional.Concatenate( "', '" )}' not given: their values are absent." );
        }
        if( resolved != null )
        {
            configuration.AddInMemoryCollection( resolved );
            monitor.Info( $"{resolved.Count} secret(s) resolved." );
        }
        if( defaulted != null )
        {
            monitor.Info( $"Secret(s) '{defaulted.Concatenate( "', '" )}' given by their development default (\"{ConfigurationSecret.DevDefaultKey}\")." );
        }
    }

    /// <summary>
    /// The configuration of a fleet (a template: "InstanceCount" or "Instances" at its root) is the one of an instance: the
    /// "Instance" key (the command line "--Instance=Red", or an environment variable) is its name or its 1-based index,
    /// and the placeholders of the values (<c>{Index}</c>, <c>{Name}</c>, <c>{n+Index}</c>, <c>{Trolley.Name}</c>
    /// where "Trolley" is the name of the App: the host assembly "Trolley.Host" without ".Host") are resolved by a last
    /// configuration source (see <see cref="ConfigurationTemplate"/>). An Opened fleet ("MaxInstanceCount") also accepts
    /// the index of a dynamic instance, after the configured ones (its name is its index). A missing or unknown instance
    /// in a fleet, an "Instance" in a host that is not a fleet, are errors.
    /// </summary>
    internal static void ApplyInstance( IActivityMonitor monitor, ConfigurationManager configuration, Assembly assembly )
    {
        const string root = "Host";
        var snapshot = new MutableConfigurationSection( root );
        // A key that a section can't hold is not a key of a fleet: an environment variable "__COMPAT_LAYER" (set by Windows
        // for a program started by its shell) is the configuration key ":COMPAT_LAYER".
        snapshot.Add( configuration.AsEnumerable().Where( kv => kv.Value != null && MutableConfigurationSection.IsValidPath( kv.Key ) ) );
        var section = new ImmutableConfigurationSection( snapshot );
        var appName = assembly.GetName().Name ?? "";
        if( appName.EndsWith( ".Host", StringComparison.OrdinalIgnoreCase ) ) appName = appName[..^5];
        var key = configuration["Instance"];
        if( !ConfigurationTemplate.TryReadInstances( monitor, section, appName, out var instances ) )
        {
            Throw.InvalidOperationException( "Invalid instances of the host: see the logs." );
        }
        if( instances == null )
        {
            if( key != null )
            {
                Throw.InvalidOperationException( $"The host is started with the instance '{key}' but its configuration has no \"InstanceCount\", \"Instances\" nor \"MaxInstanceCount\": it is not a fleet." );
            }
            return;
        }
        var instance = key != null ? instances.Find( key ) : null;
        if( instance == null )
        {
            var known = instances.Count > 0 ? $"Its instances are: '{instances.Select( i => i.Name ).Concatenate( "', '" )}'" : "It has no configured instance";
            var dynamic = instances.IsOpened && instances.MaxInstanceCount > instances.Count
                            ? instances.MaxInstanceCount == instances.Count + 1
                                ? $", and the dynamic instance {instances.MaxInstanceCount}"
                                : $", and the dynamic instances {instances.Count + 1} to {instances.MaxInstanceCount}"
                            : "";
            Throw.InvalidOperationException( $"{(key == null ? "The host is a fleet: its instance must be specified" : $"Unknown instance '{key}'")} (the \"Instance\" configuration key, \"--Instance=Name\" on the command line). {known}{dynamic}." );
        }
        var changes = ConfigurationTemplate.ResolveSection( monitor, section, instance )
                      ?? Throw.InvalidOperationException<List<KeyValuePair<string, string?>>>( $"Unable to resolve the configuration of the {instance}: see the logs." );
        monitor.Info( $"Running the {instance}: {changes.Count} configuration value(s) resolved." );
        var prefix = root + ":";
        configuration.AddInMemoryCollection( changes.Select( kv => new KeyValuePair<string, string?>( kv.Key[prefix.Length..], kv.Value ) ) );
    }
}
