using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// WHAT WAS SAID, NOT JUST WHAT IT WAS ABOUT.
	//
	// There is already an IAskConversation beside this, and it is not this. That one remembers ONE
	// SUBJECT — the item a follow-up is about — so «والتكلفة؟» can find its noun. It is a sticky
	// variable, and it was the right thing for a question box.
	//
	// A conversation is different: it is the TURNS. «مين مستني؟» … «وهو جه امتى؟» … «طيب سجله» only
	// works if the second and third sentences can see the first two, and no amount of remembering a
	// subject gets you there. The owner's word for what is missing was تفاعلي, and this is the part
	// of it nothing in the product had.
	//
	// WHAT IT HOLDS AND WHY THAT IS SAFE. The words of the conversation and nothing else — no rows,
	// no figures, no ids. Rows are fetched fresh on every turn through the same gate: company
	// re-resolved from the server, module authority re-asked, rows re-scoped. So a remembered
	// conversation can never widen what somebody may read; at worst it re-asks a question they were
	// already allowed to ask, and if their permission changed in between, the next answer refuses
	// exactly as a freshly typed one would.
	//
	// KEYED BY THE AUTHENTICATED USER as well as the conversation id, because that id is invented by
	// the browser and is therefore attacker-controlled. A guessed id reaches nobody else's words.
	// =================================================================================================
	public interface IChatMemory
	{
		/// The turns so far, oldest first. Empty for an unknown or unbound conversation.
		IReadOnlyList<ChatTurn> Turns(string? conversationId);

		void Remember(string? conversationId, ChatTurn turn);

		/// Starts again. The person pressed "new conversation", or signed out and back in.
		void Forget(string? conversationId);

		/// <summary>WHAT WE WERE LOOKING AT, not just what was said about it.</summary>
		/// <remarks>
		/// Remembering the WORDS is not enough, and a live test showed exactly why: «مين مستني؟»
		/// gathered the board and answered correctly; «وهو مستني من إمتى؟» named no subject, so the
		/// grounding was rebuilt from those four words, came back empty, and the assistant said
		/// there was no data about waiting times — while the previous turn's block still had
		/// "انتظر ٢١٧ دقيقة" written in it.
		///
		/// So the rows a turn was answered from are carried forward and reused when the next turn
		/// finds none of its own. They are a CACHE OF A READ THAT ALREADY PASSED THE GATE, never a
		/// permission: a follow-up still re-reads through the same gate first, and only falls back
		/// to this when its own words fetched nothing. It expires with the conversation.
		/// </remarks>
		string? Grounding(string? conversationId);
		void RememberGrounding(string? conversationId, string? grounding);
	}

	public sealed class ChatMemory : IChatMemory
	{
		private readonly IMemoryCache _cache;
		private readonly IHttpContextAccessor _http;

		/// An hour of silence and the thread is gone. A conversation resumed the next morning is a
		/// new conversation that happens to be with the same person about the same screen.
		private static readonly TimeSpan Forgets = TimeSpan.FromHours(1);

		/// HOW MUCH IS CARRIED FORWARD. Every turn would eventually not fit the model's context, and
		/// a context that overflows truncates from the FRONT — silently dropping the instructions
		/// that make the assistant safe. So the window is bounded here, where it can be reasoned
		/// about, rather than at the engine where it cannot.
		private const int MaxTurns = 16;

		public ChatMemory(IMemoryCache cache, IHttpContextAccessor http)
		{
			_cache = cache ?? throw new ArgumentNullException(nameof(cache));
			_http = http ?? throw new ArgumentNullException(nameof(http));
		}

		private string? Key(string? conversationId)
		{
			if (string.IsNullOrWhiteSpace(conversationId) || conversationId.Length > 64) return null;
			var user = _http.HttpContext?.User;
			if (user?.Identity?.IsAuthenticated != true) return null;
			var who = user.Identity.Name;
			if (string.IsNullOrWhiteSpace(who)) return null;
			return "chat:" + who + ":" + conversationId;
		}

		public IReadOnlyList<ChatTurn> Turns(string? conversationId)
		{
			var k = Key(conversationId);
			if (k == null) return Array.Empty<ChatTurn>();
			return _cache.TryGetValue(k, out List<ChatTurn>? t) && t != null
				? t.ToList() : Array.Empty<ChatTurn>();
		}

		public void Remember(string? conversationId, ChatTurn turn)
		{
			var k = Key(conversationId);
			if (k == null || turn == null || string.IsNullOrWhiteSpace(turn.Content)) return;

			var list = _cache.TryGetValue(k, out List<ChatTurn>? t) && t != null ? t : new List<ChatTurn>();
			list.Add(turn);
			// Whole exchanges are dropped, oldest first — never half of one. A user turn whose
			// answer has been forgotten reads to the model as a question nobody replied to.
			while (list.Count > MaxTurns) list.RemoveAt(0);
			_cache.Set(k, list, Forgets);
		}

		public void Forget(string? conversationId)
		{
			var k = Key(conversationId);
			if (k == null) return;
			_cache.Remove(k);
			_cache.Remove(k + ":ground");
		}

		public string? Grounding(string? conversationId)
		{
			var k = Key(conversationId);
			if (k == null) return null;
			return _cache.TryGetValue(k + ":ground", out string? g) ? g : null;
		}

		public void RememberGrounding(string? conversationId, string? grounding)
		{
			var k = Key(conversationId);
			if (k == null) return;
			if (string.IsNullOrWhiteSpace(grounding)) _cache.Remove(k + ":ground");
			// SHORTER THAN THE WORDS. A board moves: a queue number that was right five minutes ago
			// belongs to somebody else now. Carrying stale rows into a follow-up is worse than
			// having none, so this is the leash the turns do not need.
			else _cache.Set(k + ":ground", grounding, TimeSpan.FromMinutes(5));
		}
	}
}
