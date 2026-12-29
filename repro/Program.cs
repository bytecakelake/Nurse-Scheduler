using System;
using System.Linq;
using System.Runtime.CompilerServices;

Console.WriteLine($"RUNTIME {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
string J(System.Collections.Generic.IEnumerable<int> x) => string.Join(",", x);
Console.WriteLine("V1 Id=(uint)id,Team=1+id%2   : " + J(Enumerable.Range(1, 6).Select(id => new Box { Id = (uint)id, Team = 1 + id % 2 }).Select(b => b.Team)));
Console.WriteLine("V2 Team=1+id%2 only          : " + J(Enumerable.Range(1, 6).Select(id => new Box { Team = 1 + id % 2 }).Select(b => b.Team)));
Console.WriteLine("V3 Id,Team=id%2==0?1:2       : " + J(Enumerable.Range(1, 6).Select(id => new Box { Id = (uint)id, Team = id % 2 == 0 ? 1 : 2 }).Select(b => b.Team)));
Console.WriteLine("V4 Id,Team=(id&1)+1          : " + J(Enumerable.Range(1, 6).Select(id => new Box { Id = (uint)id, Team = (id & 1) + 1 }).Select(b => b.Team)));
Console.WriteLine("V5 Id,Team=1+id%3 (3 teams)  : " + J(Enumerable.Range(1, 6).Select(id => new Box { Id = (uint)id, Team = 1 + id % 3 }).Select(b => b.Team)));
Console.WriteLine("V6 Id,Name,Team=1+id%2       : " + J(Enumerable.Range(1, 6).Select(id => new Box { Id = (uint)id, Name = $"n{id}", Team = 1 + id % 2 }).Select(b => b.Team)));
Console.WriteLine("V7 Id=(uint)id,Team=id%2+1   : " + J(Enumerable.Range(1, 6).Select(id => new Box { Id = (uint)id, Team = id % 2 + 1 }).Select(b => b.Team)));
Console.WriteLine("V8 Id,Team=1+id%2 for-loop   : " + J(Loop()));
Console.WriteLine("V9 Id,Team=1+id%2 no lambda  : " + J(NoLambda(1)));
Console.WriteLine("V10 Id=(uint)id,Team=1+id%2 w/ id-from-param : " + J(Enumerable.Range(1, 6).Select(id => Make(id).Team)));
Console.WriteLine("V11 Id=(uint)id,Team=1+id%2,Role: " + J(Enumerable.Range(1, 6).Select(id => new Box { Id = (uint)id, Role = 1, Team = 1 + id % 2 }).Select(b => b.Team)));
static System.Collections.Generic.IEnumerable<int> Loop() { var l = new System.Collections.Generic.List<int>(); for (int id = 1; id <= 6; id++) { var b = new Box { Id = (uint)id, Team = 1 + id % 2 }; l.Add(b.Team); } return l; }
static System.Collections.Generic.IEnumerable<int> NoLambda(int from) { var l = new System.Collections.Generic.List<int>(); foreach (int id in new[] { 1, 2, 3, 4, 5, 6 }) { var b = new Box { Id = (uint)id, Team = 1 + id % 2 }; l.Add(b.Team); } return l; }
[MethodImpl(MethodImplOptions.NoInlining)] static Box Make(int id) => new Box { Id = (uint)id, Team = 1 + id % 2 };
class Box { public uint Id; public int Team; public string Name; public int Role; }
