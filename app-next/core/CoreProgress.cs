namespace Switcher.Core;

/// <summary>How far a long service call is. The host owns the job and turns this into <c>job.progress</c>.</summary>
public sealed record CoreProgress(int Done, int Total, string Text);
