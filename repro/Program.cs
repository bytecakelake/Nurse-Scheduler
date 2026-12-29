using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Collections.Generic;

Console.WriteLine($"RUNTIME {Environment.Version} {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
Console.WriteLine("A 1+id%2      : " + string.Join(",", Enumerable.Range(1, 6).Select(id => 1 + id % 2)));
Console.WriteLine("B id%2        : " + string.Join(",", Enumerable.Range(1, 6).Select(id => id % 2)));
Console.WriteLine("C F1(1+id%2)  : " + string.Join(",", Enumerable.Range(1, 6).Select(F1)));
Console.WriteLine("D F2(id%2+1)  : " + string.Join(",", Enumerable.Range(1, 6).Select(F2)));
Console.WriteLine("E F3(1+id%4)  : " + string.Join(",", Enumerable.Range(1, 6).Select(F3)));
Console.WriteLine("F F4(id%3+1)  : " + string.Join(",", Enumerable.Range(1, 6).Select(F4)));
Console.WriteLine("G F5 obj init : " + string.Join(",", Enumerable.Range(1, 6).Select(id => new Box { Id = (uint)id, Team = 1 + id % 2 }).Select(b => b.Team)));
Console.WriteLine("H F6 (uint)(1+id%2): " + string.Join(",", Enumerable.Range(1, 6).Select(id => (uint)(1 + id % 2))));
[MethodImpl(MethodImplOptions.NoInlining)] static int F1(int id) => 1 + id % 2;
[MethodImpl(MethodImplOptions.NoInlining)] static int F2(int id) => id % 2 + 1;
[MethodImpl(MethodImplOptions.NoInlining)] static int F3(int id) => 1 + id % 4;
[MethodImpl(MethodImplOptions.NoInlining)] static int F4(int id) => id % 3 + 1;
class Box { public uint Id; public int Team; }
