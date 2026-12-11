using System.Runtime.CompilerServices;

// The tests exercise the queue file and the connection policy directly: they are the parts a window never
// touches, and they are where a kill or a refusal is either survived or not.
[assembly: InternalsVisibleTo("Downseed.Engine.Tests")]
