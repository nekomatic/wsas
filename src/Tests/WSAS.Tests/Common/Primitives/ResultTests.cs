using WSAS.Common.Primitives;

namespace WSAS.Tests.Common.Primitives;

[TestClass]
public sealed class ResultTests
{
    [TestMethod(DisplayName = "Populates TryGetValue, clears TryGetError, and ignores fallback in ValueOr when Ok.")]
    public void Ok_ReturnsValueAndNoError()
    {
        var result = Result<string, int>.Ok(42);

        Assert.IsTrue(result.TryGetValue(out int value));
        Assert.AreEqual(42, value);
        Assert.IsFalse(result.TryGetError(out string? error));
        Assert.IsNull(error);
        Assert.AreEqual(42, result.ValueOr(-1));
    }

    [TestMethod(DisplayName = "Populates TryGetError, clears TryGetValue, and returns fallback from ValueOr when Err.")]
    public void Err_ReturnsErrorAndFallback()
    {
        var result = Result<string, int>.Err("boom");

        Assert.IsFalse(result.TryGetValue(out int value));
        Assert.AreEqual(0, value);
        Assert.IsTrue(result.TryGetError(out string? error));
        Assert.AreEqual("boom", error);
        Assert.AreEqual(-1, result.ValueOr(-1));
    }

    [TestMethod(DisplayName = "Transforms and executes only the active branch when matching Ok and Err results.")]
    public void Match_ExecutesMatchingBranchOnly()
    {
        var ok = Result<string, int>.Ok(10);
        var err = Result<string, int>.Err("bad");

        string okText = ok.Match(v => $"ok:{v}", e => $"err:{e}");
        string errText = err.Match(v => $"ok:{v}", e => $"err:{e}");

        Assert.AreEqual("ok:10", okText);
        Assert.AreEqual("err:bad", errText);

        int okCalled = 0;
        int errCalled = 0;
        ok.Match(_ => okCalled++, _ => errCalled++);
        err.Match(_ => okCalled++, _ => errCalled++);

        Assert.AreEqual(1, okCalled);
        Assert.AreEqual(1, errCalled);
    }

    [TestMethod(DisplayName = "Transforms Ok values while passing Err values through untouched when mapping.")]
    public void Map_TransformsOnlyOk()
    {
        var ok = Result<string, int>.Ok(5);
        var err = Result<string, int>.Err("err");

        Result<string, string> mappedOk = ok.Map(v => (v * 2).ToString());
        Result<string, string> mappedErr = err.Map(v => (v * 2).ToString());

        Assert.AreEqual(Result<string, string>.Ok("10"), mappedOk);
        Assert.AreEqual(Result<string, string>.Err("err"), mappedErr);
    }

    [TestMethod(DisplayName = "Transforms Err values while passing Ok values through untouched when mapping errors.")]
    public void MapErr_TransformsOnlyErr()
    {
        var ok = Result<string, int>.Ok(5);
        var err = Result<string, int>.Err("err");

        Result<int, int> mappedOk = ok.MapErr(e => e.Length);
        Result<int, int> mappedErr = err.MapErr(e => e.Length);

        Assert.AreEqual(Result<int, int>.Ok(5), mappedOk);
        Assert.AreEqual(Result<int, int>.Err(3), mappedErr);
    }

    [TestMethod(DisplayName = "Chains computations on Ok and short-circuits on Err when binding.")]
    public void Bind_ChainsOkAndPropagatesErr()
    {
        var ok = Result<string, int>.Ok(7);
        var err = Result<string, int>.Err("initial");

        bool errCallbackInvoked = false;
        Result<string, int> boundOk = ok.Bind(v => Result<string, int>.Ok(v + 3));
        Result<string, int> boundToErr = ok.Bind(_ => Result<string, int>.Err("failed-in-bind"));
        Result<string, int> boundErr = err.Bind(v =>
        {
            errCallbackInvoked = true;
            return Result<string, int>.Ok(v + 3);
        });

        Assert.AreEqual(Result<string, int>.Ok(10), boundOk);
        Assert.AreEqual(Result<string, int>.Err("failed-in-bind"), boundToErr);
        Assert.AreEqual(Result<string, int>.Err("initial"), boundErr);
        Assert.IsFalse(errCallbackInvoked);
    }

    [TestMethod(DisplayName = "Recovers or remaps Err results while passing Ok results through untouched when binding errors.")]
    public void BindErr_RecoversErrAndPreservesOk()
    {
        var ok = Result<string, int>.Ok(7);
        var err = Result<string, int>.Err("err");

        bool okCallbackInvoked = false;
        Result<int, int> recovered = err.BindErr(e => Result<int, int>.Ok(e.Length));
        Result<int, int> remappedErr = err.BindErr(e => Result<int, int>.Err(e.Length * 10));
        Result<int, int> preservedOk = ok.BindErr(e =>
        {
            okCallbackInvoked = true;
            return Result<int, int>.Err(e.Length);
        });

        Assert.AreEqual(Result<int, int>.Ok(3), recovered);
        Assert.AreEqual(Result<int, int>.Err(30), remappedErr);
        Assert.AreEqual(Result<int, int>.Ok(7), preservedOk);
        Assert.IsFalse(okCallbackInvoked);
    }

    [TestMethod(DisplayName = "Compares state and payload consistently for Ok and Err equality members.")]
    public void Equality_ComparesStateAndPayload()
    {
        var ok1 = Result<string, int>.Ok(0);
        var ok2 = Result<string, int>.Ok(0);
        var okDiff = Result<string, int>.Ok(1);
        var err1 = Result<string, int>.Err("e");
        var err2 = Result<string, int>.Err("e");
        var errDiff = Result<string, int>.Err("f");

        Assert.IsTrue(ok1 == ok2);
        Assert.AreEqual(ok1.GetHashCode(), ok2.GetHashCode());
        Assert.IsTrue(ok1 != okDiff);
        Assert.IsTrue(err1 == err2);
        Assert.AreEqual(err1.GetHashCode(), err2.GetHashCode());
        Assert.IsTrue(err1 != errDiff);
        Assert.IsTrue(ok1 != err1);
        Assert.IsTrue(ok1.Equals((object)ok2));
        object unrelated = "not-a-result";
        Assert.IsFalse(ok1.Equals(unrelated));
    }
}
