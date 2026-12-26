// csc /out:local-test\AutoCleanTests.exe src\MemoryCleaner.cs tests\AutoCleanTests.cs
using System;
using quickHide;

class AutoCleanTests
{
    static void Main()
    {
        var policy = new AutoCleanPolicy();
        Action<int,int,bool> check = (second, load, expected) => {
            if (policy.ShouldClean(load, 70, TimeSpan.FromSeconds(second)) != expected)
                throw new Exception("Unexpected decision at " + second);
        };
        for (int i = 3; i <= 27; i += 3) check(i, 71, false);
        check(30, 69, false);
        for (int i = 33; i <= 57; i += 3) check(i, 70, false);
        policy.ResetSamples(); // 配置重载
        for (int i = 60; i <= 84; i += 3) check(i, 70, false);
        check(87, 70, true);
        policy.OnClean(TimeSpan.FromSeconds(87));
        for (int i = 90; i < 687; i += 3) check(i, 99, false);
        policy.OnClean(TimeSpan.FromSeconds(687)); // 手动清理
        for (int i = 690; i < 1314; i += 3) check(i, 99, false);
        check(1314, 99, true);
        Console.WriteLine("PASS AutoCleanPolicy");
    }
}
