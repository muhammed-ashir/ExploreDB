using System.Collections.Generic;
using ExploreDB.Services.Learning;

namespace ExploreDB.Services
{
    public static class LearningData
    {
        public static List<LearningTopic> GetTopics()
        {
            var topics = new List<LearningTopic>();
            topics.AddRange(QueryFoundationsTopics.GetTopics());
            topics.AddRange(JoinsAndSetsTopics.GetTopics());
            topics.AddRange(AggregationWindowTopics.GetTopics());
            topics.AddRange(CtesTempTopics.GetTopics());
            topics.AddRange(DataModTransactionsTopics.GetTopics());
            topics.AddRange(StoredProcsDebuggingTopics.GetTopics());
            topics.AddRange(IndexingPerformanceTopics.GetTopics());
            return topics;
        }
    }
}
