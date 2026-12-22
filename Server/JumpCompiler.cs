using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using ModLab;
using System.Text.RegularExpressions;

// Compile a small, total subset of C# by evaluating every input. Reject unsupported syntax
// even in unreachable branches. Nothing produced by the worker is invoked as CLR code.
static class JumpCompiler
{
    internal record Result(string Program, int[] Speeds);
    delegate int Expr(int state, bool grounded, bool pressed);
    delegate int? Statement(ref int state, bool grounded, bool pressed);
    static InvalidDataException Error(string reason) => new InvalidDataException(reason);

    public static Result Compile(string body, string prompt, int expectedCount)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > 1600 || body.Contains('#') ||
            body.Count(c=>c is '(' or '{' or '!')>64)
            throw Error("Expected one short braced method body.");
        var parsed=SyntaxFactory.ParseStatement(body);
        if (parsed is not BlockSyntax block || parsed.ContainsDiagnostics || block.DescendantNodes().Count()>140)
            throw Error("Invalid syntax or too many operations.");
        var step=Lower(block);
        var rows=new List<int>();
        for(int before=0;before<JumpTable.States;before++)
        for(int flags=0;flags<4;flags++) {
            int state=before;
            int speed=step(ref state,(flags&2)!=0,(flags&1)!=0) ?? throw Error("Missing return path.");
            if (state<0 || state>=JumpTable.States || speed<0 || speed>140 || (flags%2==0 && speed!=0))
                throw Error("Every row must stay in 0..7 and return 0..140. Idle must return zero.");
            rows.Add(state*256+speed);
        }
        var program="MLJ1,"+string.Join(',',rows);
        var vm=new JumpTable(program);
        int required = Regex.IsMatch(prompt,@"\b(double|two|2)\b", RegexOptions.IgnoreCase) ? 2 :
                       Regex.IsMatch(prompt,@"\b(triple|three|3)\b", RegexOptions.IgnoreCase) ? 3 : expectedCount;
        if (expectedCount!=required || required<1 || required>7) throw Error("Jump count differs from request.");
        int[] speeds=new int[required];
        for(int cycle=0;cycle<3;cycle++) {
            if (cycle!=1) vm.Step(true,false);
            for(int press=0; press<required+3;press++) {
                int speed=vm.Step(press==0,true);
                if (press<required) {
                    if (speed==0 || (cycle>0 && speeds[press]!=speed)) throw Error("Missing jump or landing reset.");
                    speeds[press]=speed;
                } else if (speed!=0) throw Error("Extra jump beyond declared count.");
                for(int i=0;i<cycle*6+1;i++) vm.Step(false,false);
            }
        }
        vm.VerifySequence(speeds);
        return new Result(program,speeds);
    }

    static Statement Lower(StatementSyntax node)
    {
        if(node is BlockSyntax b) {
            var items=b.Statements.Select(Lower).ToArray();
            return (ref int s,bool g,bool p)=>{
                foreach(var item in items) {
                    int? result=item(ref s,g,p);
                    if(result!=null) return result;
                }
                return null;
            };
        }
        if(node is IfStatementSyntax test) {
            var condition=Value(test.Condition,true);
            var yes=Lower(test.Statement);
            var no=test.Else==null?null:Lower(test.Else.Statement);
            return (ref int s,bool g,bool p)=>condition(s,g,p)!=0?yes(ref s,g,p):no?.Invoke(ref s,g,p);
        }
        if(node is ReturnStatementSyntax ret && ret.Expression!=null) {
            var value=Value(ret.Expression,false);
            return (ref int s,bool g,bool p)=>value(s,g,p);
        }
        if(node is ExpressionStatementSyntax {Expression:AssignmentExpressionSyntax set}
            && set.IsKind(SyntaxKind.SimpleAssignmentExpression) && set.Left.ToString()=="state") {
            var value=Value(set.Right,false);
            return (ref int s,bool g,bool p)=>{s=value(s,g,p);return null;};
        }
        throw Error("Only if/else, state = expression and return are allowed.");
    }

    static Expr Value(ExpressionSyntax node, bool boolean)
    {
        if(node is ParenthesizedExpressionSyntax group) return Value(group.Expression,boolean);
        if(node is IdentifierNameSyntax name)
            return (name.Identifier.Text,boolean) switch {
                ("grounded",true)=> (s,g,p)=>g?1:0,
                ("pressed",true)=> (s,g,p)=>p?1:0,
                ("state",false)=> (s,g,p)=>s,
                _=> throw Error("Invalid variable or type.")
            };
        if(!boolean && node is LiteralExpressionSyntax {Token.Value:int number} && number>=0 && number<=140)
            return (s,g,p)=>number;
        if(boolean && node is PrefixUnaryExpressionSyntax unary && unary.IsKind(SyntaxKind.LogicalNotExpression)) {
            var inner=Value(unary.Operand,true);
            return (s,g,p)=>1-inner(s,g,p);
        }
        if(node is BinaryExpressionSyntax binary) {
            string op=binary.OperatorToken.Text;
            bool logical=op is "&&" or "||";
            if(boolean==(op is "+" or "-")) throw Error("Expression type mismatch.");
            var a=Value(binary.Left,logical);
            var b=Value(binary.Right,logical);
            return op switch {
                "&&" => (s,g,p)=>a(s,g,p)*b(s,g,p),
                "||" => (s,g,p)=>Math.Max(a(s,g,p),b(s,g,p)),
                "==" => (s,g,p)=>a(s,g,p)==b(s,g,p)?1:0,
                "!=" => (s,g,p)=>a(s,g,p)!=b(s,g,p)?1:0,
                "<" => (s,g,p)=>a(s,g,p)<b(s,g,p)?1:0,
                ">" => (s,g,p)=>a(s,g,p)>b(s,g,p)?1:0,
                "<=" => (s,g,p)=>a(s,g,p)<=b(s,g,p)?1:0,
                ">=" => (s,g,p)=>a(s,g,p)>=b(s,g,p)?1:0,
                "+" => (s,g,p)=>a(s,g,p)+b(s,g,p),
                "-" => (s,g,p)=>a(s,g,p)-b(s,g,p),
                _ => throw Error("Operator outside jump language.")
            };
        }
        throw Error("Expression outside jump language.");
    }
}
