// Stops any answer in the whole test run that writes far more properties than an answer may need, before it fills the memory.
using NUnit.Framework;

namespace UnityMCP.Editor.Tests
{
    [SetUpFixture]
    public class RunawayAnswerGuard
    {
        // The largest answer of a test has about 100,000 properties. A test can set a lower maximum for its own budget.
        private const long MaxProperties = 500000;

        [OneTimeSetUp]
        public void SetMaximum() => MCPServerMethods.AnswerBudget.DefaultMaxProperties = MaxProperties;

        [OneTimeTearDown]
        public void RemoveMaximum() => MCPServerMethods.AnswerBudget.DefaultMaxProperties = long.MaxValue;
    }
}
