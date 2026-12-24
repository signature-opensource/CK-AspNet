using CK.AppIdentity;

namespace CK.Setup.HttpEndpoint;

/// <summary>
/// The configurator's plugin of CK.AppIdentity.HttpEndpoint: it shows the URL of the web endpoint of the parties in the architecture of the System
/// (<see cref="HttpEndpointAnalyzer"/>).
/// </summary>
public sealed class HttpEndpointCKonfPlugin : ICKonfPlugin
{
    /// <inheritdoc />
    public void Register( ICKonfRegistry registry ) => registry.AddAnalyzer<HttpEndpointConfiguration>( new HttpEndpointAnalyzer() );
}
