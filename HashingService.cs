using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Security.Cryptography;
using BlockChain_1.Models;

namespace BlockChain_1
{
    public class HashingService
    {
        public string ComputeHash(Block block)
        {
            //Заголовок блоку: замість усіх транзакцій — один Merkle Root
            var blockData = $"{block.Index}{block.TimeStamp}{block.MerkleRoot}{block.PreviousHash}{block.Nonce}{block.DifficultyAtMining}";
            return ComputeHash(blockData);
        }

        private string ComputeHash(string input)
        {
            using (var sha256 = SHA256.Create())
            {
                var bytes = Encoding.UTF8.GetBytes(input);
                var hashBytes = sha256.ComputeHash(bytes);
                return BitConverter.ToString(hashBytes).Replace("-", "").ToLower();
            }
        }

        //Хеш листа — однієї транзакції
        public string ComputeLeafHash(Transaction tx)
        {
            return ComputeHash(tx.ToRawString());
        }

        //Хеш пари вузлів (порядок важливий: Hash(A+B) != Hash(B+A))
        public string CombineHashes(string left, string right)
        {
            return ComputeHash(left + right);
        }

        //Рівні дерева з готових хешів листя: [0] — листя, останній — корінь
        public List<List<string>> GetMerkleLevelsFromHashes(List<string> leafHashes)
        {
            var levels = new List<List<string>>();
            if (leafHashes == null || leafHashes.Count == 0)
            {
                return levels;
            }

            var hashes = new List<string>(leafHashes);
            levels.Add(hashes);

            while (hashes.Count > 1)
            {
                var newHashes = new List<string>();
                for (int i = 0; i < hashes.Count; i += 2)
                {
                    if (i + 1 < hashes.Count)
                    {
                        newHashes.Add(CombineHashes(hashes[i], hashes[i + 1]));
                    }
                    else
                    {
                        //Непарний — переносимо без змін
                        newHashes.Add(hashes[i]);
                    }
                }
                hashes = newHashes;
                levels.Add(hashes);
            }

            return levels;
        }

        //Рівні дерева з транзакцій
        public List<List<string>> GetMerkleLevels(List<Transaction> transactions)
        {
            var leafHashes = transactions?.Select(ComputeLeafHash).ToList() ?? new List<string>();
            return GetMerkleLevelsFromHashes(leafHashes);
        }

        //Корінь з готових хешів листя
        public string ComputeMerkleRootFromHashes(List<string> leafHashes)
        {
            var levels = GetMerkleLevelsFromHashes(leafHashes);
            return levels.Count == 0 ? string.Empty : levels[levels.Count - 1][0];
        }

        //Корінь з транзакцій
        public string ComputeMerkleRoot(List<Transaction> transactions)
        {
            var leafHashes = transactions?.Select(ComputeLeafHash).ToList() ?? new List<string>();
            return ComputeMerkleRootFromHashes(leafHashes);
        }

        //Перевірка доказу: дані транзакції + сусідні хеші + корінь. Інші транзакції НЕ потрібні.
        public bool VerifyMerkleProof(Transaction tx, MerkleProof proof, string merkleRoot)
        {
            if (tx == null || proof == null || string.IsNullOrEmpty(merkleRoot))
            {
                return false;
            }

            var current = ComputeLeafHash(tx);

            foreach (var step in proof.Steps)
            {
                current = step.Position == SiblingPosition.Left
                    ? CombineHashes(step.Hash, current)
                    : CombineHashes(current, step.Hash);
            }

            return current == merkleRoot;
        }
    }
}
