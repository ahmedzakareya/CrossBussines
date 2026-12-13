using System;
using System.IO;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// SKILLS LOADED FROM DISK — what loads, what is refused, and that the shipped ones still point at
	// acts the product has. Every refusal is pinned next to a control that LOADS, so a test that passes
	// because the parser refuses everything cannot pass here.
	// =================================================================================================
	public class AiSkillsTests
	{
		private const string Valid = """
			---
			name: demo-skill
			description: A demo.
			allowed-tools: billing.collect
			metadata:
			  module: Hospital
			  action: bill
			  title-ar: مهارة تجريبية
			  title-en: Demo skill
			  keywords: تحصيل تجريبي, demo collect
			---
			## العربية
			1. افتح الشاشة.
			2. حصّل المبلغ. {act:billing.collect}
			## English
			1. Open the screen.
			2. Take the payment. {act:billing.collect}
			""";

		private static (AiSkill? Skill, string? Reason) Parse(string text, string folder = "demo-skill", params string[] extra)
			=> AiSkillFile.Parse(folder, text, new[] { "SKILL.md" }.Concat(extra), "test");

		[Fact]
		public void A_well_formed_skill_loads_with_its_steps_paired_and_its_act_attached()
		{
			var (s, why) = Parse(Valid);
			Assert.True(s != null, why);
			Assert.Equal(2, s!.Steps.Count);
			Assert.Null(s.Steps[0].Act);
			Assert.Equal("billing.collect", s.Steps[1].Act);
			Assert.Equal("حصّل المبلغ.", s.Steps[1].Text.Ar);
			Assert.Equal("Take the payment.", s.Steps[1].Text.En);
			Assert.Equal(new[] { "تحصيل تجريبي", "demo collect" }, s.Keywords);
		}

		[Theory]
		[InlineData("scripts/run.py")]
		[InlineData("tool.ps1")]
		[InlineData("helper.dll")]
		[InlineData("x.unknownext")]
		public void A_skill_carrying_anything_but_text_and_pictures_is_refused(string file)
		{
			Assert.NotNull(Parse(Valid, "demo-skill", "references/notes.md", "assets/a.png").Skill);   // control
			var (s, why) = Parse(Valid, "demo-skill", file);
			Assert.Null(s);
			Assert.Contains("never runs", why);
		}

		[Fact]
		public void The_name_must_equal_its_folder()
		{
			var (s, why) = Parse(Valid, "other-folder");
			Assert.Null(s);
			Assert.Contains("folder", why);
		}

		[Fact]
		public void A_skill_with_no_authority_is_not_loaded()
		{
			var (s, why) = Parse(Valid.Replace("  module: Hospital\n", "").Replace("  module: Hospital\r\n", ""));
			Assert.Null(s);
			Assert.Contains("authority", why);
		}

		[Fact]
		public void A_step_may_only_name_an_act_the_skill_declares()
		{
			var (s, why) = Parse(Valid.Replace("allowed-tools: billing.collect", "allowed-tools: billing.close"));
			Assert.Null(s);
			Assert.Contains("allowed-tools", why);
		}

		[Fact]
		public void The_two_languages_must_pair_step_for_step()
		{
			var (s, why) = Parse(Valid.Replace("1. Open the screen.", "1. Open the screen.\n3. An extra step."));
			Assert.Null(s);
			Assert.Contains("pair", why);
		}

		[Fact]
		public void A_screen_the_product_does_not_serve_is_refused()
		{
			Assert.NotNull(Parse(Valid.Replace("  keywords:", "  screen: Hospital/Bills\n  keywords:")).Skill);   // control
			var (s, why) = Parse(Valid.Replace("  keywords:", "  screen: Hospital/NoSuchScreen\n  keywords:"));
			Assert.Null(s);
			Assert.Contains("no screen", why);
		}

		[Fact]
		public void Every_shipped_skill_loads_and_names_only_acts_the_product_has()
		{
			var root = Root();
			var catalog = new AiSkillCatalog(new[] { new AiSkillRoot(root, "built-in") });
			Assert.True(catalog.Rejected.Count == 0,
				string.Join("\n", catalog.Rejected.Select(r => $"{r.Folder}: {r.Reason}")));
			Assert.NotEmpty(catalog.Skills);

			var acts = PageAiInstances.All<IPageAction>().Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
			var missing = catalog.Skills.SelectMany(s => s.Acts.Where(a => !acts.Contains(a)).Select(a => $"{s.Name} → {a}")).ToList();
			Assert.True(missing.Count == 0, "Skills point at acts that do not exist: " + string.Join(", ", missing));
		}

		[Fact]
		public void An_installed_skill_may_add_but_never_replace_a_shipped_one_and_loads_without_a_restart()
		{
			var temp = Path.Combine(Path.GetTempPath(), "cb-skills-" + Guid.NewGuid().ToString("N"));
			var builtIn = Path.Combine(temp, "built-in");
			var installed = Path.Combine(temp, "installed");
			try
			{
				Write(builtIn, "demo-skill", Valid);
				Directory.CreateDirectory(installed);
				var catalog = new AiSkillCatalog(new[] { new AiSkillRoot(builtIn, "built-in"), new AiSkillRoot(installed, "installed") });
				Assert.Single(catalog.Skills);

				// Copied in while running: the same name is refused, a new one loads.
				Write(installed, "demo-skill", Valid);
				Write(installed, "second-skill", Valid.Replace("name: demo-skill", "name: second-skill"));
				Assert.Equal(new[] { "demo-skill", "second-skill" }, catalog.Skills.Select(s => s.Name).OrderBy(n => n));
				var refused = Assert.Single(catalog.Rejected);
				Assert.Equal("installed", refused.Source);
				Assert.Contains("never replace", refused.Reason);
				Assert.Equal("built-in", catalog.Skills.Single(s => s.Name == "demo-skill").Source);
			}
			finally { try { Directory.Delete(temp, true); } catch { } }
		}

		private static void Write(string root, string folder, string text)
		{
			var dir = Path.Combine(root, folder);
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, "SKILL.md"), text);
		}

		private static string Root()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CrossBuy", "AiSkills"))) dir = dir.Parent;
			Assert.NotNull(dir);
			return Path.Combine(dir!.FullName, "CrossBuy", "AiSkills");
		}
	}
}
