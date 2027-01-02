using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Local;

/// <summary>Downloads the models on first use into the plugin's data folder (pinned revisions, SHA-256 checked).</summary>
public sealed class ModelStore
{
    /// <param name="Name">Local file name.</param>
    /// <param name="Remote">Path in the repository, when it differs from <paramref name="Name"/>.</param>
    public sealed record ModelFile(string Name, long Size, string Sha256, string? Remote = null);

    /// <param name="Key">Folder name under the models folder.</param>
    public sealed record ModelSet(string Key, string What, string BaseUrl, ModelFile[] Files)
    {
        public long TotalBytes => Files.Sum(f => f.Size);
    }

    public const string ParakeetRepo = "istupakov/parakeet-tdt-0.6b-v2-onnx";
    public const string ParakeetRevision = "41d4fb3bd557d47b9d48e0af8160f2fe7d3c05b9";

    public static readonly ModelFile[] ParakeetFiles =
    {
        new("config.json", 221, "eaab520009b972fb278a2ecdadb80661031aac7d14cda8b23b6a89eefe1ddd1c"),
        new("vocab.txt", 9384, "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d"),
        new("decoder_joint-model.int8.onnx", 16218774, "17de74bc12c87e81556d22d811a836cdab8ff271ea4aedb66c8122422e692804"),
        new("encoder-model.int8.onnx", 636386400, "cae99be49f7c3534ca5325aa268a824cea7892041683d52e2827d6797b1da93f"),
    };

    public static readonly ModelSet Parakeet = new("parakeet-tdt-0.6b-v2-int8", "speech model",
        $"https://huggingface.co/{ParakeetRepo}/resolve/{ParakeetRevision}/", ParakeetFiles);

    // Helsinki-NLP Opus-MT (Apache-2.0), ONNX export by Xenova (int8 encoder + merged decoder)
    public static readonly ModelSet OpusEnSv = new("opus-mt-en-sv-int8", "English→Swedish translation model",
        "https://huggingface.co/Xenova/opus-mt-en-sv/resolve/33d522d806c041cdebecd549c558d22a2b9b4ea4/", new ModelFile[]
        {
            new("config.json", 1376, "5e2d3cf07dc92aa6c6dd82b9d552a4c1d7ef43f60c5054804ac2e4ee232e552d"),
            new("vocab.json", 1404356, "460d831ec477916c208f144b0d2368385d78626b946dca077a3e86ae33f0f644"),
            new("source.spm", 790085, "70d69a2c08a7a2c18e4529c8ff62886aad2f8fd0e94fedeafe4bafc47a5f0d69"),
            new("encoder_model_int8.onnx", 48340249, "9cb3ab1d4cc47259e7950c1478b36edd17ffe869202fded42d284cadebe191a3", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 55592446, "4c7a2d6d78ede57d86040898e41d00ae3b163cd3e18ceaa680f47a847c4c1084", "onnx/decoder_model_merged_int8.onnx"),
        });

    public static readonly ModelSet OpusEnEs = new("opus-mt-en-es-int8", "English→Spanish translation model",
        "https://huggingface.co/Xenova/opus-mt-en-es/resolve/4b002a4c7edd54a7ced58877258b87f7efd3f892/", new ModelFile[]
        {
            new("config.json", 1468, "499eae1f97eeba63172fc884f92fd727ae803b7ceb79c0f653aa4b011152af2f"),
            new("vocab.json", 1720044, "b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163"),
            new("source.spm", 801636, "4dd547c24816a335e7b0b2e63376a8f1b3cbfc671eda5ab808dd44fdadaa8791"),
            new("encoder_model_int8.onnx", 52726553, "6527d0b9983fca39166e97475b6328c8d49c34749b0ac7ab4e5457711f140ee1", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 60013018, "f5025bc7b2f391da048b13deb8ec5217e3dba3039181362d139562335fb4aaef", "onnx/decoder_model_merged_int8.onnx"),
        });

    // more target languages (run 117): Opus-MT by Helsinki-NLP (Apache-2.0), ONNX exports by Xenova like the two above
    public static readonly ModelSet OpusEnDe = new("opus-mt-en-de-int8", "English→German translation model",
        "https://huggingface.co/Xenova/opus-mt-en-de/resolve/1ca130c44c4c5441ef16d48aae521a424ab644f7/", new ModelFile[]
        {
            new("config.json", 1411, "517955ebf66cd6523f9982851dd41771b74fb2d9c00b4933ba2922ac7a63336f"),
            new("vocab.json", 1389436, "d5acea957b265a78554999144459c5e391e0df525864edc8287bc090290baa44"),
            new("source.spm", 768489, "678f2a1177d8389f67b66299762dcc4fc567e89b07e212ba91b0c56daecf47ce"),
            new("encoder_model_int8.onnx", 49193752, "204dd3224aea8037aeab218468c353201af6654743ef91cd3e312f97663a2b73", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 56452617, "8417c9f165adcc558faac699b66fcc944e0a1ecf47877b8ce0e6702442cdecc0", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusEnFr = new("opus-mt-en-fr-int8", "English→French translation model",
        "https://huggingface.co/Xenova/opus-mt-en-fr/resolve/28726206f80896b90035bd99cccd5cc1e151f916/", new ModelFile[]
        {
            new("config.json", 1411, "b522b73fcc86f77981349c1df2a2e041eed0dbcbea4acf2635019cf21d51ffc0"),
            new("vocab.json", 1458196, "f2ba9c69ae20f96b8bd821239a9152be422394f980350b77907cffc183db5f2d"),
            new("source.spm", 778395, "173e9f493a668fe396d599e28d414a201193094e6ffd7a4678e5aab0f6d3d838"),
            new("encoder_model_int8.onnx", 49917209, "2388a07757358d877d4ba258ce55e0ff58082e7c8598589cffcb1a31a7e2fbf3", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 57181726, "c3eef411baa5d59a2faf3997e20f0d1beac065586741718873c1164e0ac1b852", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusEnDa = new("opus-mt-en-da-int8", "English→Danish translation model",
        "https://huggingface.co/Xenova/opus-mt-en-da/resolve/33862dc071a5cc43e821e60742553c501c587e77/", new ModelFile[]
        {
            new("config.json", 1376, "9c4c6652a8bfd906673b85194060e4fc13bb5521f7357f3cb573c6d6c37c7947"),
            new("vocab.json", 1499868, "c329aacdc29f1f83df0a4d32ded5858405cccb3ff45558fb2dd0f07d04ad558b"),
            new("source.spm", 788462, "08d1d21ea3f6f80f06484db753c1a60238b2acfe4aa0fafd496be869857f697f"),
            new("encoder_model_int8.onnx", 49618200, "307423d2eb85005f6bf48a33be2c7b6278624590a3a9bc616bf938c04e1988e7", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 56880381, "096b9eacc3896c40e0c5ea683b2265b22360cc52aa495ff63a13e021c0e1a05e", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusEnFi = new("opus-mt-en-fi-int8", "English→Finnish translation model",
        "https://huggingface.co/Xenova/opus-mt-en-fi/resolve/4e5799273dbd7cce94c1e99cc9d3acb9f191b8eb/", new ModelFile[]
        {
            new("config.json", 1356, "ae3b9d95d8e812898f9fdf6b18d0c8a594b2514b604dfb391947bf1086093be4"),
            new("vocab.json", 1722260, "5b96eb2965f1f9e0d52408bf83bfa113b3ae32cefd1f6d4f8529966db5938ad1"),
            new("source.spm", 803110, "412535c7eb38271082f86d9574881af46057dddaf17be876da8021557104a488"),
            new("encoder_model_int8.onnx", 52726553, "3f233c9f51491970d75e1451e69f929d748a47df340b6cc68c9d34b32984d70f", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 60013018, "baeb5678fdbb2449fd99abdee88e6bb0acbc88221ced51ba9e90ff8c2e6b300d", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusEnNl = new("opus-mt-en-nl-int8", "English→Dutch translation model",
        "https://huggingface.co/Xenova/opus-mt-en-nl/resolve/c3a0541231a7329b4492809fc2bd7ab7d2ceb0bc/", new ModelFile[]
        {
            new("config.json", 1376, "3469caf791a6a038451e418d4254434087c94afc7d9676c03d38b9c64ce258c5"),
            new("vocab.json", 1794274, "b1fba91c620564d90848c5f77b03f13d17949790f8e7c7741e4a8ea13b8b0d91"),
            new("source.spm", 789525, "d05781fde84b8793191528a7a176e1b17f96265388f602379ee6ae3139f59141"),
            new("encoder_model_int8.onnx", 53764376, "3857b90ec2dd0d5f2f4bb637dbe6f6f9e80d9cbed55391d1aa943cffa0cc628f", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 61058949, "3c6bf76b6711dfc3e73d7bf85b3964bd40f425b35d6b721118233b71b9a1ccd4", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusEnIt = new("opus-mt-en-it-int8", "English→Italian translation model",
        "https://huggingface.co/Xenova/opus-mt-en-it/resolve/075406e3c8c2c30634d4a1bd8f00c21d9e162011/", new ModelFile[]
        {
            new("config.json", 1376, "1cf40ab3aa16e8b6ea7c9766981de1da705a161564c0d5ad187c1e62e5c8ee85"),
            new("vocab.json", 2511647, "40c98ffc0013f2f09ed9127418131738ad9c2de4d8f7f52d52532332bb2bf78c"),
            new("source.spm", 789468, "2efff2c37e51842c2817a6770280979b5dd803cebbe2928e576d42a888f89537"),
            new("encoder_model_int8.onnx", 60423960, "af0c1ef4fcd9c472e591cf7babd42ca3c3bae3f0cf2e1353c55b123638dc9bd0", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 67770561, "c0334a57c21714aac08c1229684e28013f9a290d7fbd5bd0d513e19c7a73bfc6", "onnx/decoder_model_merged_int8.onnx"),
        });
    // Norwegian has no small model: the Nordic tc-big Opus-MT (CC-BY-4.0, Helsinki-NLP), quantized ONNX export by
    // client-onnx-hub, told the target with >>nob<<
    public static readonly ModelSet OpusEnNo = new("opus-mt-tc-big-en-gmq-int8", "English→Norwegian translation model",
        "https://huggingface.co/client-onnx-hub/opus-mt-tc-big-en-gmq/resolve/b1962d2e930f2b3796910954d77626ffd88f319d/", new ModelFile[]
        {
            new("config.json", 1018, "55e584b4b40f69ee12f3b39062b05abf1083925b602b6929028f18a8d860f47d"),
            new("vocab.json", 1338331, "6ba9ec351c453286a43b8a9fda6664b6e1daf2c1121b40de515d7812425418b8"),
            new("source.spm", 794427, "05f3dec886e0b8ce55a962aa0f1c747b9606c6068d76e3e840ed9a0d2b64ce57"),
            new("encoder_model_int8.onnx", 132987883, "ec87605688e27715e105a7d3b5443694e506239cee6f2d927e3680b4c4a02a10", "onnx/encoder_model_quantized.onnx"),
            new("decoder_model_merged_int8.onnx", 214875925, "fd7bfa9bf232d43509d399998ba3ce270ece26f5601b4f062618ee46a3cffcbf", "onnx/decoder_model_merged_quantized.onnx"),
        });

    // speech in other languages (run 119): NVIDIA Parakeet-TDT 0.6B v3 (25 European languages, CC-BY-4.0), ONNX export by
    // istupakov like the English v2, and Opus-MT into English (Apache-2.0, Xenova exports)
    public static readonly ModelSet ParakeetV3 = new("parakeet-tdt-0.6b-v3-int8", "speech model for other languages",
        "https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx/resolve/14bad591109f9512ad41f964d38c55b3c5d4a67e/", new ModelFile[]
        {
            new("config.json", 221, "eaab520009b972fb278a2ecdadb80661031aac7d14cda8b23b6a89eefe1ddd1c"),
            new("vocab.txt", 93939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
            new("decoder_joint-model.int8.onnx", 23543873, "4a4a463225c6fb65618ce2d26b4a38e825a372a170b7dcbc1cd23a3e6d6dc5b0"),
            new("encoder-model.int8.onnx", 636386400, "9aae7296cc0207f48dab8f983a8a359ec21cf7bdc224d0e70af1a817681cc441"),
        });

    public static readonly ModelSet OpusSvEn = new("opus-mt-sv-en-int8", "Swedish→English translation model",
        "https://huggingface.co/Xenova/opus-mt-sv-en/resolve/63a40256869b6a2b29a84e47aa7f03524fa5f3a2/", new ModelFile[]
        {
            new("config.json", 1376, "dfcd75781057f34a0fe027f3c85336b88b8a0c9ae788575bb8057281872623d5"),
            new("vocab.json", 1404356, "460d831ec477916c208f144b0d2368385d78626b946dca077a3e86ae33f0f644"),
            new("source.spm", 815294, "845278915ae2a708063110903d08c1e75ebb36607ef16ec9530955e1e95e62b8"),
            new("encoder_model_int8.onnx", 48340248, "0f4c7e37461d5caa2bb5f1c0e48949663dcedf25c829d0141d1a0f3d004a0610", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 55592445, "bbacb1a63e687a862925aaee45d80fda32f3a8672523e0ddd39d263192132826", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusDaEn = new("opus-mt-da-en-int8", "Danish→English translation model",
        "https://huggingface.co/Xenova/opus-mt-da-en/resolve/6496d5e47a016552357be8f06294096609256ac4/", new ModelFile[]
        {
            new("config.json", 1376, "ae9bd343d197231b82cb92382199f820665e75d0d26ee9b51c9881782d4e3640"),
            new("vocab.json", 1499868, "c329aacdc29f1f83df0a4d32ded5858405cccb3ff45558fb2dd0f07d04ad558b"),
            new("source.spm", 819654, "c97d12d35fe411947392d927f0be14985e2ea0e5cf258164db7f37780563ca15"),
            new("encoder_model_int8.onnx", 49618200, "be9df1baf4beed56c7ee080322fd4de6c4ff7d7d281d337f15557b2ba15f2340", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 56880381, "6dad6baca431530ead7f8b71b8c2651b4187457cc11221018fe0148dfd0cfd24", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusFiEn = new("opus-mt-fi-en-int8", "Finnish→English translation model",
        "https://huggingface.co/Xenova/opus-mt-fi-en/resolve/a623e4812687be788e3ab720c8a950ab64704793/", new ModelFile[]
        {
            new("config.json", 1389, "9ff0e3a1c47345550bc568858b9e2817011f20a798886e31f2610d4d179d370d"),
            new("vocab.json", 1497241, "df0ff4337b256c5a4709f0c427430d3fc9977fe8cf03b89ad4a45e02faefd6d2"),
            new("source.spm", 831865, "82fcb74f79c5f5b5bf0fe73f7dfb6a646efa50ffb4b2a0cd564a1193c78a032e"),
            new("encoder_model_int8.onnx", 49991448, "032b03fa40dd27f71fe5192855098dafa77b0cedead6a971cc28245f94449b43", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 57256545, "69c9b266b106845755caa686e821fff21466d543f3c6a3c80aa1e9c65412bee0", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusDeEn = new("opus-mt-de-en-int8", "German→English translation model",
        "https://huggingface.co/Xenova/opus-mt-de-en/resolve/399dfd68706739fffd503f876093e455ae268a06/", new ModelFile[]
        {
            new("config.json", 1376, "6754743ec4754957d8552dad869d1314f3af6626b67446ec4cebe5e2fbaa0fc4"),
            new("vocab.json", 1389436, "d5acea957b265a78554999144459c5e391e0df525864edc8287bc090290baa44"),
            new("source.spm", 796845, "bbd1f495eea99c8e21ae086d9146e0fa7b096c3dfdd9ba07ab8b631889df5c9b"),
            new("encoder_model_int8.onnx", 49193753, "e871635e7f43e575b5ffe876f989e89e7e4a0334e5046f73e13010af99abdfb4", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 56452618, "ff9eb46e105cd890c9652914ae27b457a0a631f28b2b666a4232092ffe6d9b4c", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusFrEn = new("opus-mt-fr-en-int8", "French→English translation model",
        "https://huggingface.co/Xenova/opus-mt-fr-en/resolve/6b166a182780e118c997879d0ad5be4b53671644/", new ModelFile[]
        {
            new("config.json", 1411, "6c2851f154d7b88c7767e4fdcf8a5694a36a456bfa6cbcde1b13fdbade3b56f6"),
            new("vocab.json", 1458196, "f2ba9c69ae20f96b8bd821239a9152be422394f980350b77907cffc183db5f2d"),
            new("source.spm", 802397, "78d0e717c77053f1c4b856d8661d9cb87c64f083a35418c087b9146300e4f585"),
            new("encoder_model_int8.onnx", 49917209, "efdbaf8dd1dd32b8c08c9492837783b7e13fce2c37d00a4330cf23d76b9416c4", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 57181726, "aae1cb516ce394943b589d297bb9b2c541e67cebd3fb34657fa8c0325123ef61", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusEsEn = new("opus-mt-es-en-int8", "Spanish→English translation model",
        "https://huggingface.co/Xenova/opus-mt-es-en/resolve/eadfd7c658a9d8929ac3b8e996b68a68e2c7d480/", new ModelFile[]
        {
            new("config.json", 1433, "fab3a7f93185bc5aa7b419f6a1e6e74d98c8f2a506c94493d3019bf46da3478d"),
            new("vocab.json", 1720044, "b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163"),
            new("source.spm", 825924, "e236ee6d866b635c0142114f8647f39831f9d92534aa2aad75c942f6a78ad0e3"),
            new("encoder_model_int8.onnx", 52726552, "95c683fb78df9130c1e55f08d800034317cfec7e5e4158952837e49b8e5002af", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 60013017, "b82f5aea7ae48a982a12a4e7515da064c364c52e327a25d0b75e7edce4d97194", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusItEn = new("opus-mt-it-en-int8", "Italian→English translation model",
        "https://huggingface.co/Xenova/opus-mt-it-en/resolve/fd0b89b9c052adc1f2f64152f555aa17353728be/", new ModelFile[]
        {
            new("config.json", 1376, "4b82a23b7a91b213a934db70d0a33712a739fdd7c5686b02d89642d7dcfc7ac4"),
            new("vocab.json", 2530593, "08e5b03ab20b2b9b85d41aed1b36dce2650afcb6e96274a06b7869b2e06884d5"),
            new("source.spm", 813709, "1bd307e2756991d470e4b40172147f7889b46a323b1a9a2150e66274825b1f21"),
            new("encoder_model_int8.onnx", 60600089, "018a2ea5923c123a71db07ca359c031840d43f2d8d2e0ceae3919f0903cf6678", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 67948066, "1b866284a289f399fba918049526706a3b1cc3a451d8c16e61d35a85329bb69c", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusNlEn = new("opus-mt-nl-en-int8", "Dutch→English translation model",
        "https://huggingface.co/Xenova/opus-mt-nl-en/resolve/82c42d95d1508037cbe7172d85fd4e940a2f3584/", new ModelFile[]
        {
            new("config.json", 1376, "e03f36d5475954f1c09b08d0da68d6ea06a051e299a399e740554ed768d2a99c"),
            new("vocab.json", 1794274, "b1fba91c620564d90848c5f77b03f13d17949790f8e7c7741e4a8ea13b8b0d91"),
            new("source.spm", 813866, "f538d23d4b30641cd97c608d2a83890d503aa1286a5560f19ef949404a786e94"),
            new("encoder_model_int8.onnx", 53764376, "0f978e5657b9134a08e57626301529e6c202e1bfbb9d3f963b780fb6f9a8270c", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 61058949, "50783bce5397c91f7e03617f084ebe9d83f1c6d5ae2070f4b76fec9f7191aacd", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusPlEn = new("opus-mt-pl-en-int8", "Polish→English translation model",
        "https://huggingface.co/Xenova/opus-mt-pl-en/resolve/aeaf0e003b045248c28a559a5ce6027b54ebdaba/", new ModelFile[]
        {
            new("config.json", 1376, "98ccffdad4d25169e4621b05b70824b93855fcc1ac9e917a6faef0ead4d6c799"),
            new("vocab.json", 1642111, "bd1a4fc17902ffffd8266b1b734c67ce64ce2d9e37a9da8c1f160d1edef69794"),
            new("source.spm", 834921, "86b3b5f9de4f5ed9c46321bab1f865e3aa9ddf63094e89b49dd515aeafa79ce4"),
            new("encoder_model_int8.onnx", 51922201, "5b87495cfd2c338bab661c026946442c4b35765ba558207bdf442dec624f5b56", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 59202382, "e2f5d70129beb0374f78bc65baed4fa6c9838ea80793846beeb2cc5fa314e89b", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusRuEn = new("opus-mt-ru-en-int8", "Russian→English translation model",
        "https://huggingface.co/Xenova/opus-mt-ru-en/resolve/afe8c6c738ec81b6d033fd8f44f9678a639a7c67/", new ModelFile[]
        {
            new("config.json", 1376, "60dc7d0906dbe42a1d740cdd7e84ce1534685b81fbe16005a0301adac69086ce"),
            new("vocab.json", 2726796, "5cf0d95d930d8d3e783c9e2f46a72f08b43a18060dab4ddefbcb66a733efedcb"),
            new("source.spm", 1080169, "745998e51ba5b058e38b7ac7765c25c43ed5c1c39cc92b27163b9b2e323c9d7c"),
            new("encoder_model_int8.onnx", 51455257, "82eca56c2a21856e09a8398d303c1f0980e0a8b08473027d4fe23209ed3c4500", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 58731790, "1f546ff0748573f5fa49e391de3c62de320a610778326ebc4ecad8d3edb201f0", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusUkEn = new("opus-mt-uk-en-int8", "Ukrainian→English translation model",
        "https://huggingface.co/Xenova/opus-mt-uk-en/resolve/b2ad6afa424aaeff8913ff350860b7a7b7c0a607/", new ModelFile[]
        {
            new("config.json", 1376, "40aceb41a0b2d5822100b08cf6b80f13a246e1104ec4bdf0904d62661b75063a"),
            new("vocab.json", 2490886, "e8b45188b1db6a4e0f960813e1bd493948ab0bc4d57b069ea03e77a78b7567d4"),
            new("source.spm", 1007605, "7abd810b2df512e6fe177f8732f6a0b3107614c84cc52aba20d805b4cb0d7b6b"),
            new("encoder_model_int8.onnx", 50978585, "8d75b912467ec62a2b720707af9e390e04998de66d3dfe8d49a2c0b4c986c2c6", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 58251394, "e4723be813a58a9fd82b40d99e4c5ad0e553c618458579ed671e73c6f6ae460e", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusCsEn = new("opus-mt-cs-en-int8", "Czech→English translation model",
        "https://huggingface.co/Xenova/opus-mt-cs-en/resolve/c9f7336d1cf49ba5b7a412cba3b86999fa781716/", new ModelFile[]
        {
            new("config.json", 1376, "db113ab9487da89ff417e50033d87fe084ebc18465677ddbaae62bd323a8d461"),
            new("vocab.json", 1721470, "47ef94974271468a6d5dfddd40db2c5251ff5bfccb8b9fe4eee17ed28ed3e663"),
            new("source.spm", 829548, "a2e6d98cdd54d80ad404ad493a7755e723c8d619e998840eba682e3e3fe25e33"),
            new("encoder_model_int8.onnx", 51450648, "48bf5dd47554d079657e61f0bc136707b1b71c34bf578a9931a027ffb387104d", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 58727145, "794e460fbf9777696a813d8242ee75e5212405718cdd1f678870c883b17ff289", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusHuEn = new("opus-mt-hu-en-int8", "Hungarian→English translation model",
        "https://huggingface.co/Xenova/opus-mt-hu-en/resolve/c9e8a7617fb4cb4fca3785c5bb22cfe457cde00b/", new ModelFile[]
        {
            new("config.json", 1376, "5a93f022de4c82b858d12df9dfafeff11142c2861cfe5009c420060f9fdf7eb4"),
            new("vocab.json", 1690844, "a298c9bcefb63d18f091ef18d674a6b78a424b910aa6c0df1698dfbb3fb79252"),
            new("source.spm", 849914, "e53f2bee88be1541f17929195532b2c77e5bbd6dfb69aeb0589d8fe457a2b6b0"),
            new("encoder_model_int8.onnx", 51457305, "58613c144cfd72d79556fed2fbe3926b2ec1013f85aef8e87283b5c565baeacc", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 58733854, "9dab412ed121ac7314a2799cc40f7dca3f9a52393c9180f4c419536350af4242", "onnx/decoder_model_merged_int8.onnx"),
        });
    public static readonly ModelSet OpusEtEn = new("opus-mt-et-en-int8", "Estonian→English translation model",
        "https://huggingface.co/Xenova/opus-mt-et-en/resolve/58104952b730220eb7a9cdbbe19533a064f40dc0/", new ModelFile[]
        {
            new("config.json", 1376, "c24668722d1926a295b6c118ebedb05af93c2c8dbfd46e604c95bacbc6cd6b6b"),
            new("vocab.json", 1464263, "51026e734d953ed6350959c286a4bf47c51cb0b34df03f6002e286307031bb66"),
            new("source.spm", 825401, "b05417b4c18e87989d8663eda31cf4bd869da34229fb8d44c57d9e51000799be"),
            new("encoder_model_int8.onnx", 49585433, "48e30ec4bdcbef13a456cb65efbbc16bc13eae8f12f36e08fad6283e986e8ec6", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 56847358, "d0a3aea96daa46077ad69de45b5861bdb3a9ad088df90c449c39bfb888580ad2", "onnx/decoder_model_merged_int8.onnx"),
        });

    // CED tiny (Apache-2.0), AudioSet's sound classes, ONNX export by the sherpa-onnx project: confirms singing, for
    // leaving song lyrics out (run 363)
    public static readonly ModelSet Songs = new("ced-tiny", "sound model for song lyrics",
        "https://huggingface.co/k2-fsa/sherpa-onnx-ced-tiny-audio-tagging-2024-04-19/resolve/efe3a5cfad74e56598d855d055006903adc00e38/", new ModelFile[]
        {
            new("model.int8.onnx", 6133417, "73aa22e783115f6a4ae169b36089907e07d0fd44795595eddea9c1bfc74cc945"),
        });

    // WeSpeaker ResNet34-LM speaker embedding trained on VoxCeleb (WeSpeaker, Apache-2.0 code; the VoxCeleb-trained model
    // CC-BY-4.0), ONNX export by the sherpa-onnx project, for speaker dashes (run 118)
    public static readonly ModelSet Speaker = new("wespeaker-resnet34-lm", "voice model for speaker dashes",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/", new ModelFile[]
        {
            new("wespeaker_en_voxceleb_resnet34_LM.onnx", 26530589, "ce2c5db3fb2c438f1d58de35577c951bc27ea0d41ef74968de4a480a1a59e39b"),
        });

    // PaddleOCR (Apache-2.0): PP-OCRv3 mobile text detector and PP-OCRv5 English recogniser, ONNX export by monkt
    public static readonly ModelSet ScreenText = new("ppocr-en", "on-screen text reader",
        "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/", new ModelFile[]
        {
            new("det.onnx", 2429873, "ee40e80071ba3a320d4efda75f3e22047a7d049e9bf7bcaaf9daea23fc21b935", "detection/v3/det.onnx"),
            new("rec.onnx", 7830888, "4e16deb22c4da6468bdca539b2cd3c8687825538b67109177c47d359ab994cd7", "languages/english/rec.onnx"),
            new("dict.txt", 1416, "e025a66d31f327ba0c232e03f407ae8d105e1e709e7ccb3f408aa778c24e70d6", "languages/english/dict.txt"),
        });

    /// <summary>The English→<paramref name="lang"/> translation model.</summary>
    public static ModelSet Translation(string lang) => lang switch
    {
        "sv" => OpusEnSv,
        "es" => OpusEnEs,
        "de" => OpusEnDe, "fr" => OpusEnFr, "da" => OpusEnDa, "fi" => OpusEnFi, "nl" => OpusEnNl, "it" => OpusEnIt, "no" => OpusEnNo,
        _ => throw new ArgumentException($"no built-in translation model for '{lang}'", nameof(lang)),
    };

    /// <summary>The target token a multi-language translation model needs for <paramref name="lang"/>, or null.</summary>
    public static string? TranslationToken(string lang) => lang == "no" ? "nob" : null;

    private readonly string _root;
    private readonly ModelSet _parakeet;
    private readonly HttpClient _http;
    private readonly ILogger _log;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>A download that receives nothing for this long is abandoned and resumed.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public int MaxAttempts { get; init; } = 4;

    /// <summary>Free bytes on the volume holding a folder, or null when that cannot be told (replaceable for tests).</summary>
    public Func<string, long?> FreeBytes { get; init; } = DefaultFreeBytes;

    /// <summary>Kept free beyond the download itself, so Jellyfin's own database and logs are not starved.</summary>
    public const long DiskMargin = 200L * 1024 * 1024;

    private static long? DefaultFreeBytes(string dir)
    {
        try { return new DriveInfo(Path.GetFullPath(dir)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    public ModelStore(string root, HttpClient http, ILogger log, ModelFile[]? files = null, string? baseUrl = null)
    {
        _root = root; _http = http; _log = log;
        _parakeet = files is null && baseUrl is null ? Parakeet
            : Parakeet with { BaseUrl = baseUrl ?? Parakeet.BaseUrl, Files = files ?? Parakeet.Files };
    }

    /// <summary>Checks each present file of <paramref name="set"/> in <paramref name="dir"/> against its SHA-256 and deletes the
    /// ones that don't match. Returns their names.</summary>
    public static List<string> RemoveDamaged(string dir, ModelSet set)
    {
        var bad = new List<string>();
        foreach (var f in set.Files)
        {
            var path = Path.Combine(dir, f.Name);
            try
            {
                if (!File.Exists(path)) continue;
                string hash;
                using (var s = File.OpenRead(path)) hash = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
                if (hash == f.Sha256) continue;
                File.Delete(path); bad.Add(f.Name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return bad;
    }

    public string DirOf(ModelSet set) => Path.Combine(_root, set.Key);

    /// <summary>The model folders on disk (each directly under the models folder) and their size in bytes.</summary>
    public List<(string Key, long Bytes)> OnDisk()
    {
        if (!Directory.Exists(_root)) return new();
        return new DirectoryInfo(_root).EnumerateDirectories()
            .Select(d => (d.Name, d.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)))
            .OrderByDescending(x => x.Item2).ToList();
    }

    /// <summary>Removes every model folder except those of <paramref name="keep"/>; returns the bytes freed. Only folders
    /// directly under the models folder are touched (run 136: models of settings turned off stayed on disk for good,
    /// 2.7 GB after trying Cohere Transcribe 2).</summary>
    public long RemoveExcept(IEnumerable<ModelSet> keep)
    {
        var keys = keep.Select(k => k.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long freed = 0;
        foreach (var (key, bytes) in OnDisk().Where(x => !keys.Contains(x.Key)))
        {
            try { Directory.Delete(Path.Combine(_root, key), recursive: true); freed += bytes; _log.LogInformation("Asubz: removed the unused model folder {Key} ({MB} MB)", key, bytes / 1048576); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.LogWarning("Asubz: could not remove the model folder {Key}: {Error}", key, e.Message); }
        }
        return freed;
    }

    public string ParakeetDir => DirOf(_parakeet);

    public static long TotalBytes => Parakeet.TotalBytes;

    /// <summary>True when the speech model is complete (hashes are checked when downloading).</summary>
    public bool IsReady() => IsReady(_parakeet);

    /// <summary>True when every file of the set is present with the expected size.</summary>
    public bool IsReady(ModelSet set) =>
        set.Files.All(f => new FileInfo(Path.Combine(DirOf(set), f.Name)) is { Exists: true } fi && fi.Length == f.Size);

    public Task<string> EnsureParakeetAsync(IProgress<double>? progress, CancellationToken ct) => EnsureAsync(_parakeet, progress, ct);

    /// <summary>Bytes of <paramref name="set"/> not yet downloaded (a partial download counts as missing).</summary>
    public long MissingBytes(ModelSet set) =>
        set.Files.Where(f => !(new FileInfo(Path.Combine(DirOf(set), f.Name)) is { Exists: true } fi && fi.Length == f.Size)).Sum(f => f.Size);

    /// <summary>Downloads whatever is missing of <paramref name="set"/> and returns its folder.</summary>
    public async Task<string> EnsureAsync(ModelSet set, IProgress<double>? progress, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = DirOf(set);
            Directory.CreateDirectory(dir);
            long total = set.TotalBytes, done = 0;

            // say "disk full" up front instead of failing after hundreds of MB, with retries that cannot help
            long need = set.Files.Sum(f =>
            {
                var dest = Path.Combine(dir, f.Name);
                if (new FileInfo(dest) is { Exists: true } fi && fi.Length == f.Size) return 0L;
                var part = new FileInfo(dest + ".part");
                return f.Size - (part.Exists && part.Length < f.Size ? part.Length : 0);
            });
            if (need > 0 && FreeBytes(dir) is long free && free < need + DiskMargin)
                throw new IOException($"not enough disk space for the {set.What}: needs {need / 1048576 + 1} MB plus {DiskMargin / 1048576} MB headroom, " +
                    $"only {free / 1048576} MB free in {dir}");

            foreach (var f in set.Files)
            {
                var dest = Path.Combine(dir, f.Name);
                if (new FileInfo(dest) is { Exists: true } fi && fi.Length == f.Size) { done += f.Size; continue; }
                _log.LogInformation("Asubz: downloading {What} file {Name} ({MB} MB)", set.What, f.Name, Math.Max(1, f.Size / 1048576));
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        var start = done;
                        await DownloadAsync(set.BaseUrl + (f.Remote ?? f.Name), f, dest + ".part", got => progress?.Report((start + got) / (double)total), ct).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception e) when (attempt < MaxAttempts && !ct.IsCancellationRequested
                        && e is HttpRequestException or IOException or TimeoutException)
                    {
                        _log.LogWarning("Asubz: download of {Name} interrupted ({Error}); resuming (attempt {N})", f.Name, e.Message, attempt + 1);
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * attempt)), ct).ConfigureAwait(false);
                    }
                }
                File.Move(dest + ".part", dest, overwrite: true);
                done += f.Size;
            }
            progress?.Report(1);
            return dir;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Downloads into <paramref name="part"/>, resuming what is already there (HTTP Range), and verifies size and
    /// SHA-256. A read that delivers nothing for <see cref="StallTimeout"/> throws <see cref="TimeoutException"/>.</summary>
    private async Task DownloadAsync(string url, ModelFile f, string part, Action<long> onBytes, CancellationToken ct)
    {
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have >= f.Size) { File.Delete(part); have = 0; }

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            stall.CancelAfter(StallTimeout);
            using var r = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            r.EnsureSuccessStatusCode();
            if (have > 0 && r.StatusCode != System.Net.HttpStatusCode.PartialContent) have = 0;   // server ignored the range

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            await using (var dst = new FileStream(part, have > 0 ? FileMode.Open : FileMode.Create, FileAccess.ReadWrite))
            {
                // hash what we already have, then append
                int n;
                if (have > 0)
                {
                    dst.SetLength(have);
                    while ((n = await dst.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) sha.AppendData(buf, 0, n);
                }
                await using var src = await r.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                long got = have;
                while (true)
                {
                    stall.CancelAfter(StallTimeout);
                    n = await src.ReadAsync(buf, stall.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    sha.AppendData(buf, 0, n);
                    got += n;
                    if (got > f.Size) break;   // not the file we pinned: don't keep filling the disk
                    onBytes(got);
                }
                if (got < f.Size) throw new IOException($"connection closed after {got} of {f.Size} bytes");
                var hash = got == f.Size ? Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() : "(too long)";
                if (got != f.Size || hash != f.Sha256)
                {
                    dst.Close(); File.Delete(part);
                    // a resumed .part may be left over from an older or broken download: start over (retried)
                    if (have > 0) throw new IOException($"resumed download of {f.Name} did not verify; starting it over");
                    throw new InvalidDataException($"download of {f.Name} is corrupt (size {got}, sha256 {hash})");
                }
                // on the disk before the rename: after a power cut a file of the right size but unwritten content would
                // count as downloaded, fail every load and be fetched again in full (run 207)
                await dst.FlushAsync(ct).ConfigureAwait(false);
                dst.Flush(flushToDisk: true);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"no data from the model server for {StallTimeout.TotalSeconds:F0} s");
        }
    }
}
