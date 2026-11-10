using Xunit;

namespace Wsm.Tests.Connection;

/// <summary>
/// The tests that host the real <c>mstscax</c> ActiveX control run one after
/// another, never in parallel with another test: the control is a process-wide
/// in-proc COM server, and the RAIL tests change the environment of the whole
/// process (the former <c>WSM_RAIL_APP</c> / <c>WSM_RAIL_SHELL</c> switches),
/// which must not overlap with any other test.
/// </summary>
[CollectionDefinition("mstscax ActiveX host", DisableParallelization = true)]
public sealed class MstscaxActiveXHostCollection
{
}
