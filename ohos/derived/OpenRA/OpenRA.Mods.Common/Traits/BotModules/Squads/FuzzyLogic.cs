#region Copyright & License Information
/*
 * Copyright (c) HOpenRA Contributors
 * This file is part of HOpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenRA.Mods.Common.Fuzzy
{
	public interface IMembershipFunction
	{
		double GetValue(double x);
	}

	public sealed class TrapezoidMembershipFunction : IMembershipFunction
	{
		readonly double x1, x2, x3, x4;

		public TrapezoidMembershipFunction(double x1, double x2, double x3, double x4)
		{
			if (!(x1 <= x2 && x2 <= x3 && x3 <= x4))
				throw new ArgumentException("Trapezoid points must be non-decreasing.", nameof(x1));

			this.x1 = x1;
			this.x2 = x2;
			this.x3 = x3;
			this.x4 = x4;
		}

		public double GetValue(double x)
		{
			if (x == x1 && x == x2)
				return 1.0;
			if (x == x3 && x == x4)
				return 1.0;
			if (x <= x1 || x >= x4)
				return 0.0;
			if (x >= x2 && x <= x3)
				return 1.0;
			if (x > x1 && x < x2)
				return (x - x1) / (x2 - x1);
			return (x4 - x) / (x4 - x3);
		}
	}

	public sealed class FuzzyTerm
	{
		public FuzzyTerm(string name, IMembershipFunction membershipFunction)
		{
			Name = name;
			MembershipFunction = membershipFunction;
		}

		public string Name { get; }
		public IMembershipFunction MembershipFunction { get; }
	}

	public sealed class FuzzyVariable
	{
		readonly List<FuzzyTerm> terms = new();

		public FuzzyVariable(string name, double min, double max)
		{
			if (min > max)
				throw new ArgumentException("Maximum value must be greater than minimum one.", nameof(max));

			Name = name;
			Min = min;
			Max = max;
		}

		public string Name { get; }
		public double Min { get; }
		public double Max { get; }
		public List<FuzzyTerm> Terms => terms;

		public FuzzyTerm GetTermByName(string name)
		{
			foreach (var term in terms)
				if (term.Name == name)
					return term;

			throw new KeyNotFoundException($"Fuzzy term '{name}' was not found in variable '{Name}'.");
		}
	}

	public sealed class MamdaniFuzzySystem
	{
		enum Hedge { None, Slightly, Somewhat, Very, Extremely }

		internal abstract class Condition
		{
			public abstract double Evaluate(Dictionary<FuzzyVariable, Dictionary<FuzzyTerm, double>> fuzzified);
		}

		sealed class TermCondition : Condition
		{
			readonly FuzzyVariable variable;
			readonly FuzzyTerm term;
			readonly bool negated;
			readonly Hedge hedge;

			public TermCondition(FuzzyVariable variable, FuzzyTerm term, bool negated, Hedge hedge)
			{
				this.variable = variable;
				this.term = term;
				this.negated = negated;
				this.hedge = hedge;
			}

			public override double Evaluate(Dictionary<FuzzyVariable, Dictionary<FuzzyTerm, double>> fuzzified)
			{
				var result = fuzzified[variable][term];
				switch (hedge)
				{
					case Hedge.Slightly:
						result = Math.Cbrt(result);
						break;
					case Hedge.Somewhat:
						result = Math.Sqrt(result);
						break;
					case Hedge.Very:
						result *= result;
						break;
					case Hedge.Extremely:
						result = result * result * result;
						break;
				}

				return negated ? 1.0 - result : result;
			}
		}

		sealed class ConditionGroup : Condition
		{
			readonly List<Condition> conditions;
			readonly bool isAnd;
			readonly bool negated;

			public ConditionGroup(List<Condition> conditions, bool isAnd, bool negated)
			{
				this.conditions = conditions;
				this.isAnd = isAnd;
				this.negated = negated;
			}

			public override double Evaluate(Dictionary<FuzzyVariable, Dictionary<FuzzyTerm, double>> fuzzified)
			{
				var result = EvaluateCondition(conditions[0], fuzzified);
				for (var i = 1; i < conditions.Count; i++)
				{
					var next = EvaluateCondition(conditions[i], fuzzified);
					result = isAnd ? Math.Min(result, next) : Math.Max(result, next);
				}

				return negated ? 1.0 - result : result;
			}

			static double EvaluateCondition(Condition condition, Dictionary<FuzzyVariable, Dictionary<FuzzyTerm, double>> fuzzified)
			{
				return condition.Evaluate(fuzzified);
			}
		}

		public sealed class Rule
		{
			internal Rule(Condition condition, FuzzyVariable conclusionVariable, FuzzyTerm conclusionTerm)
			{
				Condition = condition;
				ConclusionVariable = conclusionVariable;
				ConclusionTerm = conclusionTerm;
			}

			internal Condition Condition { get; }
			internal FuzzyVariable ConclusionVariable { get; }
			internal FuzzyTerm ConclusionTerm { get; }
		}

		sealed class ConstantMembershipFunction : IMembershipFunction
		{
			readonly double value;

			public ConstantMembershipFunction(double value)
			{
				this.value = value;
			}

			public double GetValue(double x)
			{
				return value;
			}
		}

		sealed class CompositeMembershipFunction : IMembershipFunction
		{
			readonly List<IMembershipFunction> functions;
			readonly bool useMaximum;

			public CompositeMembershipFunction(List<IMembershipFunction> functions, bool useMaximum)
			{
				this.functions = functions;
				this.useMaximum = useMaximum;
			}

			public double GetValue(double x)
			{
				if (functions.Count == 0)
					return 0.0;

				var result = functions[0].GetValue(x);
				for (var i = 1; i < functions.Count; i++)
				{
					var next = functions[i].GetValue(x);
					result = useMaximum ? Math.Max(result, next) : Math.Min(result, next);
				}

				return result;
			}
		}

		readonly List<FuzzyVariable> input = new();
		readonly List<FuzzyVariable> output = new();
		readonly List<Rule> rules = new();

		public List<FuzzyVariable> Input => input;
		public List<FuzzyVariable> Output => output;
		public List<Rule> Rules => rules;

		public FuzzyVariable InputByName(string name)
		{
			foreach (var variable in input)
				if (variable.Name == name)
					return variable;

			throw new KeyNotFoundException($"Fuzzy input variable '{name}' was not found.");
		}

		public FuzzyVariable OutputByName(string name)
		{
			foreach (var variable in output)
				if (variable.Name == name)
					return variable;

			throw new KeyNotFoundException($"Fuzzy output variable '{name}' was not found.");
		}

		public Rule ParseRule(string rule)
		{
			return RuleParser.Parse(rule, Input, Output);
		}

		public Dictionary<FuzzyVariable, double> Calculate(Dictionary<FuzzyVariable, double> inputValues)
		{
			if (rules.Count == 0)
				throw new InvalidOperationException("There should be one rule as minimum.");

			var fuzzified = Fuzzify(inputValues);
			var conclusions = new Dictionary<FuzzyVariable, List<IMembershipFunction>>();
			foreach (var variable in Output)
				conclusions.Add(variable, new List<IMembershipFunction>());

			foreach (var rule in rules)
			{
				var weight = rule.Condition.Evaluate(fuzzified);
				var conclusion = new CompositeMembershipFunction(
					new List<IMembershipFunction> { new ConstantMembershipFunction(weight), rule.ConclusionTerm.MembershipFunction },
					false);
				conclusions[rule.ConclusionVariable].Add(conclusion);
			}

			var result = new Dictionary<FuzzyVariable, double>();
			foreach (var variable in Output)
			{
				var aggregate = new CompositeMembershipFunction(conclusions[variable], true);
				result.Add(variable, Defuzzify(aggregate, variable.Min, variable.Max));
			}

			return result;
		}

		Dictionary<FuzzyVariable, Dictionary<FuzzyTerm, double>> Fuzzify(Dictionary<FuzzyVariable, double> inputValues)
		{
			if (inputValues == null)
				throw new ArgumentNullException(nameof(inputValues));
			if (inputValues.Count != Input.Count)
				throw new ArgumentException("Input values count is incorrect.", nameof(inputValues));

			var result = new Dictionary<FuzzyVariable, Dictionary<FuzzyTerm, double>>();
			foreach (var variable in Input)
			{
				if (!inputValues.TryGetValue(variable, out var value))
					throw new ArgumentException($"Value for the '{variable.Name}' variable does not present.", nameof(inputValues));
				if (value < variable.Min || value > variable.Max)
					throw new ArgumentException($"Value for the '{variable.Name}' variable is out of range.", nameof(inputValues));

				var termValues = new Dictionary<FuzzyTerm, double>();
				foreach (var term in variable.Terms)
					termValues.Add(term, term.MembershipFunction.GetValue(value));
				result.Add(variable, termValues);
			}

			return result;
		}

		static double Defuzzify(IMembershipFunction membershipFunction, double min, double max)
		{
			const int steps = 50;
			var step = (max - min) / steps;

			var pointRight = 0.0;
			var valueRight = 0.0;
			var weightedRight = 0.0;
			var numerator = 0.0;
			var denominator = 0.0;

			for (var i = 0; i < steps; i++)
			{
				if (i == 0)
				{
					pointRight = min;
					valueRight = membershipFunction.GetValue(pointRight);
					weightedRight = pointRight * valueRight;
				}

				var pointLeft = pointRight;
				var pointCenter = min + step * (i + 0.5);
				pointRight = min + step * (i + 1);

				var valueLeft = valueRight;
				var valueCenter = membershipFunction.GetValue(pointCenter);
				valueRight = membershipFunction.GetValue(pointRight);

				var weightedLeft = weightedRight;
				var weightedCenter = pointCenter * valueCenter;
				weightedRight = pointRight * valueRight;

				numerator += step * (weightedLeft + 4 * weightedCenter + weightedRight) / 3.0;
				denominator += step * (valueLeft + 4 * valueCenter + valueRight) / 3.0;
			}

			return numerator / denominator;
		}

		static class RuleParser
		{
			public static Rule Parse(string text, List<FuzzyVariable> inputs, List<FuzzyVariable> outputs)
			{
				var parser = new Parser(Tokenize(text), inputs, outputs);
				parser.ExpectKeyword("if");
				var condition = parser.ParseOr();
				parser.ExpectKeyword("then");
				var conclusionVariable = parser.ReadVariable(outputs);
				parser.ExpectKeyword("is");
				parser.SkipKeyword("not");
				var conclusionTerm = conclusionVariable.GetTermByName(parser.ReadIdentifier());
				parser.ExpectEnd();

				return new Rule(condition, conclusionVariable, conclusionTerm);
			}

			static List<string> Tokenize(string text)
			{
				if (text == null)
					throw new ArgumentNullException(nameof(text));

				var tokens = new List<string>();
				var index = 0;
				while (index < text.Length)
				{
					if (char.IsWhiteSpace(text[index]))
					{
						index++;
						continue;
					}

					if (text[index] == '(' || text[index] == ')')
					{
						tokens.Add(text[index].ToString());
						index++;
						continue;
					}

					var start = index;
					while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '(' && text[index] != ')')
						index++;
					tokens.Add(text.Substring(start, index - start));
				}

				return tokens;
			}

			sealed class Parser
			{
				readonly List<string> tokens;
				readonly List<FuzzyVariable> inputs;
				readonly List<FuzzyVariable> outputs;
				int position;

				public Parser(List<string> tokens, List<FuzzyVariable> inputs, List<FuzzyVariable> outputs)
				{
					this.tokens = tokens;
					this.inputs = inputs;
					this.outputs = outputs;
				}

				public Condition ParseOr()
				{
					var conditions = new List<Condition> { ParseAnd() };
					while (SkipKeyword("or"))
						conditions.Add(ParseAnd());

					return conditions.Count == 1 ? conditions[0] : new ConditionGroup(conditions, false, false);
				}

				Condition ParseAnd()
				{
					var conditions = new List<Condition> { ParseUnary() };
					while (SkipKeyword("and"))
						conditions.Add(ParseUnary());

					return conditions.Count == 1 ? conditions[0] : new ConditionGroup(conditions, true, false);
				}

				Condition ParseUnary()
				{
					if (SkipKeyword("not"))
						return new ConditionGroup(new List<Condition> { ParseUnary() }, true, true);

					if (SkipToken("("))
					{
						var condition = ParseOr();
						ExpectToken(")");
						return condition;
					}

					return ParseCondition();
				}

				Condition ParseCondition()
				{
					var variable = ReadVariable(inputs);
					ExpectKeyword("is");
					var negated = SkipKeyword("not");
					var hedge = Hedge.None;
					if (MatchKeyword("slightly"))
					{
						hedge = Hedge.Slightly;
						position++;
					}
					else if (MatchKeyword("somewhat"))
					{
						hedge = Hedge.Somewhat;
						position++;
					}
					else if (MatchKeyword("very"))
					{
						hedge = Hedge.Very;
						position++;
					}
					else if (MatchKeyword("extremely"))
					{
						hedge = Hedge.Extremely;
						position++;
					}

					return new TermCondition(variable, variable.GetTermByName(ReadIdentifier()), negated, hedge);
				}

				public FuzzyVariable ReadVariable(List<FuzzyVariable> variables)
				{
					var name = ReadIdentifier();
					foreach (var variable in variables)
						if (variable.Name == name)
							return variable;

					throw new ArgumentException($"Fuzzy variable '{name}' was not found.", nameof(name));
				}

				public string ReadIdentifier()
				{
					if (position >= tokens.Count || tokens[position] == "(" || tokens[position] == ")")
						throw new ArgumentException("Fuzzy rule ended where an identifier was expected.");

					return tokens[position++];
				}

				public void ExpectKeyword(string keyword)
				{
					if (!SkipKeyword(keyword))
						throw new ArgumentException($"Expected '{keyword}' in fuzzy rule.", nameof(keyword));
				}

				public bool SkipKeyword(string keyword)
				{
					if (!MatchKeyword(keyword))
						return false;

					position++;
					return true;
				}

				bool MatchKeyword(string keyword)
				{
					return position < tokens.Count && string.Equals(tokens[position], keyword, StringComparison.OrdinalIgnoreCase);
				}

				void ExpectToken(string token)
				{
					if (!SkipToken(token))
						throw new ArgumentException($"Expected '{token}' in fuzzy rule.", nameof(token));
				}

				bool SkipToken(string token)
				{
					if (position < tokens.Count && tokens[position] == token)
					{
						position++;
						return true;
					}

					return false;
				}

				public void ExpectEnd()
				{
					if (position != tokens.Count)
						throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, "Unexpected token '{0}' in fuzzy rule.", tokens[position]));
				}
			}
		}
	}
}