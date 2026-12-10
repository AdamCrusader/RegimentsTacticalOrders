using System;
using System.Collections.Generic;

namespace RegimentsTacticalOrders.Installer.Tests
{
    internal sealed class AssertionFailedException : Exception
    {
        public AssertionFailedException(string message) : base(message) { }
    }

    internal static class Assert
    {
        public static void True(bool condition, string message = "Expected condition to be true.")
        {
            if (!condition)
                throw new AssertionFailedException(message);
        }

        public static void False(bool condition, string message = "Expected condition to be false.")
        {
            if (condition)
                throw new AssertionFailedException(message);
        }

        public static void Equal<T>(T expected, T actual, string message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                string detail = $"Expected <{expected}>, actual <{actual}>.";
                throw new AssertionFailedException(string.IsNullOrEmpty(message) ? detail : $"{message} {detail}");
            }
        }

        public static void Contains(string expectedSubstring, string actual, string message = null)
        {
            if (actual == null || actual.IndexOf(expectedSubstring, StringComparison.OrdinalIgnoreCase) < 0)
            {
                string detail = $"Expected string containing '{expectedSubstring}', actual '{actual}'.";
                throw new AssertionFailedException(string.IsNullOrEmpty(message) ? detail : $"{message} {detail}");
            }
        }

        public static TException Throws<TException>(Action action, string message = null) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException ex)
            {
                return ex;
            }
            catch (Exception ex)
            {
                throw new AssertionFailedException(
                    $"{message} Expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}".Trim());
            }

            throw new AssertionFailedException(
                $"{message} Expected {typeof(TException).Name} to be thrown, but no exception was thrown.".Trim());
        }
    }

    internal static class Program
    {
        private static int Main()
        {
            var tests = new List<(string Name, Action Body)>
            {
                ("Test_HarnessSmoke_PassesAndCatchesFailures", Test_HarnessSmoke_PassesAndCatchesFailures),
            };

            int passed = 0;
            int failed = 0;

            foreach (var (name, body) in tests)
            {
                try
                {
                    body();
                    Console.WriteLine($"[PASS] {name}");
                    passed++;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                    failed++;
                }
            }

            Console.WriteLine($"Summary: {passed}/{tests.Count} passed, {failed} failed.");
            return failed == 0 ? 0 : 1;
        }

        private static void Test_HarnessSmoke_PassesAndCatchesFailures()
        {
            Assert.True(true);
            Assert.Equal(4, 2 + 2);
            Assert.Throws<AssertionFailedException>(() => Assert.True(false));
        }
    }
}
