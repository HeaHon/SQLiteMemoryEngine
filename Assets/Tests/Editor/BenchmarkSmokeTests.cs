using System;
using System.Collections;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;

public class BenchmarkSmokeTests
{
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_libversion_number();

    [Test]
    public void SQLiteNativeLibraryLoads()
    {
        Assert.That(sqlite3_libversion_number(), Is.GreaterThan(3000000));
    }

    [Test]
    public void SQLiteNativeAndOrmShareOneBuilder()
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies()
            .Single(a => a.GetName().Name == "Assembly-CSharp");
        var flags = assembly.GetType("TargetFormat", true);
        var generator = assembly.GetType("BenchmarkDataGenerator", true);
        var value = Enum.Parse(flags, "SQLite_NativeC, SQLite_ORM");
        var builders = (IList)generator.GetMethod("ResolveBuilders").Invoke(null, new[] { value });
        Assert.That(builders.Count, Is.EqualTo(1));
    }
}
