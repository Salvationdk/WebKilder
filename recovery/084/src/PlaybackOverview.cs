namespace WebKilder;

internal record PlaybackOverview(int Films, int Series, int Episodes, int ImportedFilms, int ImportedSeries, int ImportedEpisodes, int Missing, int Unconfirmed, int TestStage, string TestDetail);
