using Asubz.Plugin.Local;
using Xunit;

/// <summary>2 Jan 2027: "Reed" (Reed Richards) heard as "Breath"; decoding is steered toward the cast's names.</summary>
public class NameBoostTests
{
    // a toy vocabulary: 0 end, 1 ▁Bre, 2 ath, 3 ▁Re, 4 ed, 5 ▁the, 6 ▁Rich, 7 ards
    private static readonly string[] Pieces = { "</s>", "▁Bre", "ath", "▁Re", "ed", "▁the", "▁Rich", "ards" };

    [Fact]
    public void A_name_the_model_half_hears_wins_and_one_it_hears_clearly_against_does_not()
    {
        var b = new NameBoost(Pieces, new[] { ("Reed", 1.0f) });
        var close = new float[] { 0, 3.0f, 0, 2.5f, 0, 0, 0, 0 };    // "▁Bre" 3.0, "▁Re" 2.5: the bonus tips it
        Assert.Equal(3, b.Pick(close, 0, 1));
        var clear = new float[] { 0, 6.0f, 0, 2.5f, 0, 0, 0, 0 };    // heard plainly as something else
        Assert.Equal(1, b.Pick(clear, 0, 1));
        var node = b.Next(0, 3);
        Assert.NotEqual(0, node);                                    // inside the name: "ed" goes on with it
        Assert.Equal(4, b.Pick(new float[] { 0, 0, 1.5f, 0, 1.0f, 0, 0, 0 }, node, 2));
        Assert.Equal(0, b.Next(b.Next(node, 4), 5));                 // "▁the" after the name: out of it
    }

    [Fact]
    public void After_its_first_piece_any_split_of_a_name_counts_and_a_piece_inside_a_word_never_starts_one()
    {
        // "▁Rich|ards" is the shortest spelling; "▁Rich|ar|ds" is followed too
        var pieces = new[] { "</s>", "▁Rich", "ards", "ar", "ds", "▁", "▁the" };
        var b = new NameBoost(pieces, new[] { ("Richards", 2.0f), ("Feyd-Rautha", 2.0f) });
        Assert.Equal(1, b.Count);                                    // no pieces spell "Feyd-Rautha" here
        var rich = b.Next(0, 1);
        Assert.NotEqual(0, rich);
        var viaAr = b.Next(rich, 3);
        Assert.NotEqual(0, viaAr);
        Assert.Equal(4, b.Pick(new float[] { 0, 0, 0, 0, 1.0f, 0, 1.5f }, viaAr, 6));   // "ds" finishes the name
        Assert.Equal(6, b.Pick(new float[] { 0, 0, 3.0f, 0, 0, 0, 3.1f }, 0, 6));   // "ards" alone isn't a name's start
        Assert.Equal(6, b.Pick(new float[] { 0, 0, 0, 0, 0, 2.0f, 2.1f }, 0, 6));   // the bare word start earns nothing
    }

    [Fact]   // run 356: "▁I" (for "Irulan") boosted everywhere looped the decoder on Dune
    public void A_name_begins_only_with_its_shortest_spellings_first_piece_and_not_again_at_once()
    {
        var pieces = new[] { "</s>", "▁I", "lan", "▁Iru", "ru", "▁the" };
        var b = new NameBoost(pieces, new[] { ("Irulan", 2.0f) });
        Assert.Equal(5, b.Pick(new float[] { 0, 2.0f, 0, 0, 0, 2.1f }, 0, 5));    // "▁I" (of "▁I|ru|lan") earns nothing
        Assert.Equal(3, b.Pick(new float[] { 0, 0, 0, 1.0f, 0, 2.1f }, 0, 5));    // "▁Iru" (of "▁Iru|lan") does
        Assert.Equal(5, b.Pick(new float[] { 0, 0, 0, 1.0f, 0, 2.1f }, 0, 5, last: 3));   // not right after itself
    }

    [Fact]   // run 358: Parakeet's blank ("nothing here") is never outvoted by a name
    public void Parakeet_steers_between_words_only_and_keeps_its_place_in_a_name_across_blanks()
    {
        var pieces = new[] { "<blk>", "▁Re", "ed", "▁Bre", "ath" };
        var b = new NameBoost(pieces, new[] { ("Reed", 2.0f) });
        var node = 0;
        Assert.Equal(0, ParakeetTdt.Steer(b, new float[] { 3.0f, 2.0f, 0, 0, 0 }, ref node, 0, 0, 0));   // blank stays
        Assert.Equal(0, node);
        Assert.Equal(1, ParakeetTdt.Steer(b, new float[] { 0, 2.0f, 0, 2.5f, 0 }, ref node, 3, 0, 0));   // "▁Re" over "▁Bre"
        Assert.NotEqual(0, node);
        var inReed = node;
        Assert.Equal(0, ParakeetTdt.Steer(b, new float[] { 3.0f, 0, 2.0f, 0, 0 }, ref node, 0, 1, 0));   // a blank frame
        Assert.Equal(inReed, node);
        Assert.Equal(2, ParakeetTdt.Steer(b, new float[] { 0, 0, 1.0f, 0, 2.5f }, ref node, 4, 1, 0));   // "ed" finishes it
        Assert.Equal(1, ParakeetTdt.Steer(null, new float[] { 0, 2.0f, 0, 2.5f, 0 }, ref node, 1, 0, 0)); // no names: as is
    }

    [Fact]   // run 359: from a server's most-listed roles
    public void Words_that_describe_a_role_are_not_names()
    {
        var names = Names.ForBoost(new[] { "Young Bill Randa", "Narrator (voice)", "Older Peyton Sawyer", "Herself - Host" }).Select(n => n.Name).ToList();
        Assert.Contains("Randa", names);
        Assert.Contains("Peyton", names);
        Assert.DoesNotContain("Young", names);
        Assert.DoesNotContain("Narrator", names);
        Assert.DoesNotContain("Older", names);
        Assert.DoesNotContain("Host", names);
        Assert.DoesNotContain("Narrator", Names.FromRoles(new[] { "Narrator (voice)", "Young Bill Randa" }));   // nor fixed into
    }

    [Fact]
    public void Roles_give_names_with_common_words_marked_and_titles_of_common_words_left_out()
    {
        var names = Names.ForBoost(new[] { "Reed Richards / Mr. Fantastic", "Will Byers", "Ben Grimm / The Thing", "Victor von Doom", "Invisible Woman" });
        Assert.Contains(("Reed", false), names);
        Assert.Contains(("Will", true), names);                      // a common word: the smaller bonus
        Assert.Contains(("Richards", false), names);
        Assert.Contains(("Grimm", false), names);
        Assert.DoesNotContain(names, n => n.Name is "Invisible" or "Woman" or "Thing" or "Fantastic");
    }
}
