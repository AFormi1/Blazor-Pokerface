using Pokerface.Enums;
using SQLite;
using System.ComponentModel.DataAnnotations;

namespace Pokerface.Models
{
    public class TableModel
    {
        public const int MaxNameLength = 40;

        // Higher amounts make no sense and could overflow the pot
        private const int MaxAmount = 1_000_000;
        private const string AmountError = "Muss zwischen {1} und {2} liegen";

        #region DB Properties

        [PrimaryKey, Unique]
        public int Id { get; set; }

        [Required(ErrorMessage = "Name darf nicht leer oder bereits verwendet sein")]
        [StringLength(MaxNameLength, ErrorMessage = "Name darf höchstens {1} Zeichen lang sein")]
        public string Name { get; set; } = string.Empty;

        [Range(0, MaxAmount, ErrorMessage = AmountError)]
        public int Ante { get; set; } = 5;

        [Range(0, MaxAmount, ErrorMessage = AmountError)]
        public int SmallBlind { get; set; } = 5;

        [Range(0, MaxAmount, ErrorMessage = AmountError)]
        public int BigBlind { get; set; } = 10;

        [Range(0, MaxAmount, ErrorMessage = AmountError)]
        public int MinBet { get; set; } = 5;

        [Range(0, MaxAmount, ErrorMessage = AmountError)]
        public int MaxBet { get; set; } = 10000;


        #endregion

        #region Runtime or Static Properties

        [Ignore]
        public static int MaxPlayers { get; private set; } = 8;       
        [Ignore]
        public List<PlayerModel> PlayersPending { get; set; } = new List<PlayerModel>();
        [Ignore]
        public List<PlayerModel> Players { get; set; } = new List<PlayerModel>();
        [Ignore]
        public List<PlayerModel> TheWinners { get; set; } = new();
        [Ignore]
        public int CurrentPlayer { get; set; }
        [Ignore]
        public BettingRound CurrentRound { get; set; }

        [Ignore]
        public int CurrentBet { get; set; }
        [Ignore]
        public int Pot { get; set; }
        [Ignore]
        public int DealerIndex { get; set; }
        [Ignore]
        public int SmallBlindIndex { get; set; }
        [Ignore]
        public int BigBlindIndex { get; set; }
        [Ignore]
        public bool RoundLocked { get; set; }
        [Ignore]
        public bool RoundFinished { get; set; }
        [Ignore]
        public bool PlayersGotCards { get; set; }

        #endregion

        public TableModel()
        {

        }
        public void RestartRound(List<PlayerModel> newPlayers, int lastDealerIndex)
        {
            Players = [.. newPlayers];
            RoundLocked = true;
            DealerIndex = (lastDealerIndex + 1) % Players.Count;
            SmallBlindIndex = (DealerIndex + 1) % Players.Count;
            BigBlindIndex = (DealerIndex + 2) % Players.Count;
            TheWinners = new();
            CurrentRound = BettingRound.Ante;
            Pot = 0;
            CurrentBet = 0;
            RoundFinished = false;
            CurrentPlayer = 0;
            PlayersGotCards = false;
        }
    }
}
