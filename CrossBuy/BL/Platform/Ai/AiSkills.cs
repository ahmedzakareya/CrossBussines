using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// SKILLS — LOADED FROM A FOLDER, IN THE OPEN «Agent Skills» FORMAT, AND NEVER RUN.
	//
	// The owner asked for a way to LOAD skills and use them here, the way the large suites do (SAP
	// ships thousands, Oracle and Odoo let a customer add their own). The open format the industry
	// settled on is Agent Skills: a folder holding SKILL.md, whose front matter carries a name and a
	// description and whose body is instructions. It was designed for small models — only the name and
	// description are matched up front, the body is read when one is chosen — which is exactly the
	// shape a local 4B can carry.
	//
	// WHAT A SKILL IS ALLOWED TO BE HERE, AND THE LINE IT MAY NOT CROSS.
	//
	//   · A skill is KNOWLEDGE: how a job is done, in steps, in both languages. It is matched by the
	//     same how-to matcher as acts and screen tasks, and gated by the same authority.
	//   · A skill may POINT AT ACTS the product already has — `{act:billing.collect}` in a step — so a
	//     job of several steps is walked through, and each step the assistant can do is offered as the
	//     sentence that does it. That sentence then goes through the ordinary plan → confirm → run,
	//     with the act's OWN authority re-checked on both phases. A skill grants nothing.
	//   · A skill NEVER RUNS CODE. The format allows a scripts/ folder; this product refuses any skill
	//     that carries one, by file type, rather than loading it and ignoring the scripts — a skill
	//     whose instructions lean on a script it cannot run would describe work that never happens.
	//   · A skill never reaches a model outside this machine. See [[no-external-ai]]: it is matched
	//     here, and its words are only ever shown.
	//
	// TWO FOLDERS, ONE ORDER. The skills that ship with the product (AiSkills/, tracked) load first;
	// skills a customer installs (App_Data/ai-skills, per install) load after, and one that reuses a
	// shipped name is refused — an installed file may add to the product, never quietly replace it.
	//
	// A REFUSED SKILL IS REPORTED, NOT DROPPED. Every rejection keeps its folder and its reason, so
	// "I copied the folder in and nothing happened" has an answer.
	// =================================================================================================

	/// <summary>One step of a skill, in both languages, optionally naming the act that performs it.</summary>
	public sealed record AiSkillStep(AskText Text, string? Act);

	/// <summary>A skill that loaded. Everything in it was read from its SKILL.md.</summary>
	public sealed record AiSkill(
		string Name,
		string Description,
		/// <summary>The authority needed for the skill to be so much as named — the same gate as a task.</summary>
		string Module,
		string Action,
		AskText Title,
		IReadOnlyCollection<string> Keywords,
		IReadOnlyList<AiSkillStep> Steps,
		/// <summary>The acts it points at — its `allowed-tools`, in the format's own words.</summary>
		IReadOnlyList<string> Acts,
		/// <summary>"Controller/Action" of the screen the job starts on, or null to use the first act's.</summary>
		string? Screen,
		string Source,
		string Folder);

	/// <summary>A folder that did not load, and the reason in words a person can act on.</summary>
	public sealed record AiSkillRejection(string Folder, string Source, string Reason, string? File = null);

	public interface IAiSkills
	{
		IReadOnlyList<AiSkill> Skills { get; }
		IReadOnlyList<AiSkillRejection> Rejected { get; }
	}

	/// <summary>Where skills are read from, in order. The first root is the product's own.</summary>
	public sealed record AiSkillRoot(string Path, string Source);

	// ---- reading one SKILL.md -----------------------------------------------------------------------

	/// <summary>Pure: one folder's SKILL.md and file list in, a skill or a reason out.</summary>
	/// <remarks>
	/// No file system and no DI, so every refusal below is tested on its own. The catalogue only walks
	/// folders and hands their contents here.
	/// </remarks>
	public static class AiSkillFile
	{
		public const string FileName = "SKILL.md";
		public const int MaxBytes = 64 * 1024;
		public const int MaxSteps = 20;

		// The format's own rules for a name: lowercase letters, digits and single hyphens, 64 at most,
		// and it must equal the folder's name.
		private static readonly Regex NameRule = new("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant);
		private static readonly Regex ActKeyRule = new("^[a-z]+\\.[a-z][a-z\\-]*$", RegexOptions.CultureInvariant);
		private static readonly Regex StepLine = new("^\\s*\\d+[.)]\\s+(.+)$", RegexOptions.CultureInvariant);
		private static readonly Regex ActToken = new("\\{act:([^}\\s]+)\\}", RegexOptions.CultureInvariant);

		// WHAT MAY SIT IN A SKILL FOLDER. A list of what is allowed rather than of what is not: a new
		// script type nobody thought of is refused by default, which is the direction to be wrong in.
		private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
		{
			".md", ".txt", ".png", ".jpg", ".jpeg", ".gif", ".webp",
		};

		private static readonly HashSet<string> ArabicHeadings = new(StringComparer.OrdinalIgnoreCase) { "العربية", "عربي", "ar", "arabic" };
		private static readonly HashSet<string> EnglishHeadings = new(StringComparer.OrdinalIgnoreCase) { "english", "en", "الإنجليزية", "الانجليزية" };

		/// <param name="folder">The folder's own name, which the skill's name must equal.</param>
		/// <param name="text">The whole of SKILL.md.</param>
		/// <param name="files">Every file in the folder, as paths relative to it, SKILL.md included.</param>
		public static (AiSkill? Skill, string? Reason) Parse(string folder, string text, IEnumerable<string> files, string source)
		{
			foreach (var f in files)
			{
				var ext = Path.GetExtension(f);
				if (!AllowedExtensions.Contains(ext))
					return (null, $"The folder holds “{f}”. A skill here is text only; this product never runs a file from a skill.");
			}

			if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes)
				return (null, $"{FileName} is larger than {MaxBytes / 1024} KB.");

			var body = text.Replace("\r\n", "\n").Replace('\r', '\n');
			if (body.Length > 0 && body[0] == '﻿') body = body[1..];
			if (!body.StartsWith("---\n", StringComparison.Ordinal))
				return (null, $"{FileName} must open with a front matter block between two “---” lines.");
			int close = body.IndexOf("\n---", 3, StringComparison.Ordinal);
			if (close < 0) return (null, "The front matter block is never closed with “---”.");

			var (top, meta) = ReadFrontMatter(close <= 4 ? "" : body[4..close]);
			var rest = body[(close + 4)..];

			string name = top.GetValueOrDefault("name", "");
			if (name.Length == 0) return (null, "The front matter has no “name”.");
			if (name.Length > 64 || !NameRule.IsMatch(name))
				return (null, $"The name “{name}” must be lowercase letters, digits and single hyphens, 64 at most.");
			if (!string.Equals(name, folder, StringComparison.Ordinal))
				return (null, $"The name “{name}” must equal its folder’s name “{folder}”.");

			string description = top.GetValueOrDefault("description", "");
			if (description.Length == 0) return (null, "The front matter has no “description”.");
			if (description.Length > 1024) return (null, "The description is longer than 1024 characters.");

			string module = meta.GetValueOrDefault("module", "");
			string action = meta.GetValueOrDefault("action", "");
			if (module.Length == 0 || action.Length == 0)
				return (null, "metadata must name the “module” and “action” whose authority this skill needs. A skill nobody is gated from is not loaded.");

			string titleAr = meta.GetValueOrDefault("title-ar", "");
			string titleEn = meta.GetValueOrDefault("title-en", "");
			if (titleAr.Length == 0 || titleEn.Length == 0)
				return (null, "metadata must give “title-ar” and “title-en”.");

			var keywords = meta.GetValueOrDefault("keywords", "")
				.Split(new[] { ',', '،', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Distinct(StringComparer.Ordinal).ToList();
			if (keywords.Count == 0)
				return (null, "metadata must give “keywords” — how people name this job, comma separated.");

			string? screen = meta.TryGetValue("screen", out var sc) && sc.Length > 0 ? sc : null;
			if (screen != null)
			{
				var parts = screen.Split('/');
				if (parts.Length != 2 || ScreenDirectory.For(parts[0], parts[1]) == null)
					return (null, $"metadata “screen: {screen}” names no screen this product serves.");
			}

			var acts = top.GetValueOrDefault("allowed-tools", "")
				.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Distinct(StringComparer.Ordinal).ToList();
			foreach (var a in acts)
				if (!ActKeyRule.IsMatch(a))
					return (null, $"“{a}” in allowed-tools is not an act key such as “billing.collect”.");

			var ar = Steps(rest, ArabicHeadings);
			var en = Steps(rest, EnglishHeadings);
			if (ar.Count == 0 || en.Count == 0)
				return (null, "The body needs a numbered list of steps under “## العربية” and another under “## English”.");
			if (ar.Count != en.Count)
				return (null, $"The Arabic steps ({ar.Count}) and the English steps ({en.Count}) must pair one to one.");
			if (ar.Count > MaxSteps) return (null, $"More than {MaxSteps} steps.");

			var steps = new List<AiSkillStep>();
			for (int i = 0; i < ar.Count; i++)
			{
				var (arText, arAct) = Split(ar[i]);
				var (enText, enAct) = Split(en[i]);
				if (!string.Equals(arAct, enAct, StringComparison.Ordinal))
					return (null, $"Step {i + 1} names a different act in each language.");
				if (arAct != null && !acts.Contains(arAct, StringComparer.Ordinal))
					return (null, $"Step {i + 1} names “{arAct}”, which is not in allowed-tools.");
				if (arText.Length == 0 || enText.Length == 0)
					return (null, $"Step {i + 1} is empty in one language.");
				steps.Add(new AiSkillStep(AskText.Of(arText, enText), arAct));
			}

			return (new AiSkill(name, description, module, action, AskText.Of(titleAr, titleEn), keywords,
				steps, acts, screen, source, folder), null);
		}

		private static (string Text, string? Act) Split(string step)
		{
			var m = ActToken.Match(step);
			var text = ActToken.Replace(step, "").Trim().TrimEnd('—', '-').Trim();
			return (text, m.Success ? m.Groups[1].Value : null);
		}

		/// <summary>The numbered lines under the FIRST heading whose words are one of <paramref name="headings"/>.</summary>
		private static List<string> Steps(string body, HashSet<string> headings)
		{
			var list = new List<string>();
			bool inside = false;
			foreach (var raw in body.Split('\n'))
			{
				var line = raw.TrimEnd();
				if (line.StartsWith("#", StringComparison.Ordinal))
				{
					if (inside && list.Count > 0) break;
					inside = headings.Contains(line.TrimStart('#').Trim());
					continue;
				}
				if (!inside) continue;
				var m = StepLine.Match(line);
				if (m.Success) list.Add(m.Groups[1].Value.Trim());
			}
			return list;
		}

		/// <summary>The small YAML the format uses: top-level scalars, and one nested `metadata` map.</summary>
		/// <remarks>
		/// Not a YAML parser, and it does not pretend to be one. The format's front matter is flat
		/// strings plus a string-to-string `metadata` map, and that is all this reads; anything it does
		/// not understand is skipped rather than guessed at.
		/// </remarks>
		private static (Dictionary<string, string> Top, Dictionary<string, string> Meta) ReadFrontMatter(string block)
		{
			var top = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			bool inMeta = false;
			foreach (var raw in block.Split('\n'))
			{
				if (raw.Trim().Length == 0 || raw.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
				bool indented = raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t');
				int colon = raw.IndexOf(':');
				if (colon < 0) continue;
				var key = raw[..colon].Trim();
				var value = Unquote(raw[(colon + 1)..].Trim());
				if (!indented)
				{
					inMeta = string.Equals(key, "metadata", StringComparison.OrdinalIgnoreCase) && value.Length == 0;
					if (!inMeta) top[key] = value;
				}
				else if (inMeta) meta[key] = value;
			}
			return (top, meta);
		}

		private static string Unquote(string v) =>
			v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\'')) ? v[1..^1] : v;
	}

	// ---- the catalogue ------------------------------------------------------------------------------

	/// <summary>Every skill on disk, re-read when a SKILL.md changes — no restart to install one.</summary>
	public sealed class AiSkillCatalog : IAiSkills
	{
		private readonly IReadOnlyList<AiSkillRoot> _roots;
		private readonly ILogger<AiSkillCatalog>? _log;
		private readonly object _gate = new();
		private string _stamp = "\0";
		private IReadOnlyList<AiSkill> _skills = Array.Empty<AiSkill>();
		private IReadOnlyList<AiSkillRejection> _rejected = Array.Empty<AiSkillRejection>();

		public AiSkillCatalog(IReadOnlyList<AiSkillRoot> roots, ILogger<AiSkillCatalog>? log = null)
		{
			_roots = roots ?? throw new ArgumentNullException(nameof(roots));
			_log = log;
		}

		public IReadOnlyList<AiSkill> Skills { get { Refresh(); return _skills; } }
		public IReadOnlyList<AiSkillRejection> Rejected { get { Refresh(); return _rejected; } }

		/// <summary>What is on disk now, cheaply: every folder and its SKILL.md's write time.</summary>
		private string Stamp()
		{
			var sb = new System.Text.StringBuilder();
			foreach (var r in _roots)
			{
				if (!Directory.Exists(r.Path)) continue;
				foreach (var d in Directory.GetDirectories(r.Path).OrderBy(x => x, StringComparer.Ordinal))
				{
					var f = Path.Combine(d, AiSkillFile.FileName);
					sb.Append(d).Append('|')
					  .Append(File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks : 0).Append('|')
					  .Append(Directory.GetFiles(d, "*", SearchOption.AllDirectories).Length).Append('\n');
				}
			}
			return sb.ToString();
		}

		private void Refresh()
		{
			string stamp;
			try { stamp = Stamp(); }
			catch (Exception ex) { _log?.LogWarning(ex, "Could not read the skill folders; keeping what was loaded."); return; }
			if (stamp == _stamp) return;

			lock (_gate)
			{
				if (stamp == _stamp) return;
				var skills = new List<AiSkill>();
				var rejected = new List<AiSkillRejection>();
				var names = new HashSet<string>(StringComparer.Ordinal);

				foreach (var r in _roots)
				{
					if (!Directory.Exists(r.Path)) continue;
					foreach (var dir in Directory.GetDirectories(r.Path).OrderBy(x => x, StringComparer.Ordinal))
					{
						var folder = Path.GetFileName(dir);
						try
						{
							var file = Path.Combine(dir, AiSkillFile.FileName);
							if (!File.Exists(file))
							{
								rejected.Add(new(folder, r.Source, $"The folder has no {AiSkillFile.FileName}.", file));
								continue;
							}
							var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
								.Select(p => Path.GetRelativePath(dir, p)).ToList();
							var (skill, reason) = AiSkillFile.Parse(folder, File.ReadAllText(file), files, r.Source);
							if (skill == null) { rejected.Add(new(folder, r.Source, reason!, file)); continue; }
							if (!names.Add(skill.Name))
							{
								rejected.Add(new(folder, r.Source,
									$"A skill named “{skill.Name}” is already loaded from an earlier folder; an installed skill may add, never replace.", file));
								continue;
							}
							skills.Add(skill);
						}
						catch (Exception ex)
						{
							rejected.Add(new(folder, r.Source, "The folder could not be read: " + ex.Message, Path.Combine(dir, AiSkillFile.FileName)));
						}
					}
				}

				foreach (var x in rejected)
					_log?.LogWarning("[AI-SKILLS] Skill {File} ({Source}) was REFUSED and will never be offered: {Reason}", x.File ?? x.Folder, x.Source, x.Reason);

				_skills = skills;
				_rejected = rejected;
				_stamp = stamp;
			}
		}
	}
}
