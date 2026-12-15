using Xunit;

// ChallengeSession holds one solver and one clearance in statics: it is one piece of process-wide state. The four classes
// in PageFetchRetryTests - the retry family, the fetch family, the challenge-itself family and the concurrency family -
// are four xUnit collections, so xUnit runs them in parallel, and a test that expects a refusal can see a solver another
// test installed, take the browser path and succeed on the second scripted answer. That is how
// "a challenge is an answer and is asked once" went red on the runner while passing here. The assembly runs serially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
