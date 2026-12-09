<script setup>
import { ref, onMounted } from 'vue'
import * as signalR from '@microsoft/signalr'

// 比分與狀態變數
const matchId = ref('match_01')
const teamAName = ref('選手/隊伍 A')
const teamBName = ref('選手/隊伍 B')
const scoreA = ref(0)
const scoreB = ref(0)
const setA = ref(0)
const setB = ref(0)
const currentSet = ref(1)
const server = ref('A')

let connection = null

onMounted(async () => {
  // 建立與 C# 後端 (Port 5190) 的 SignalR 連線
  connection = new signalR.HubConnectionBuilder()
    .withUrl("http://localhost:5190/scoreHub")
    .withAutomaticReconnect()
    .build()

  // 接收來自後端的比分廣播
  connection.on("ReceiveScoreUpdate", (recvMatchId, aScore, bScore, aSet, bSet, curSet, recvServer) => {
    if (recvMatchId === matchId.value) {
      scoreA.value = aScore
      scoreB.value = bScore
      setA.value = aSet
      setB.value = bSet
      currentSet.value = curSet
      server.value = recvServer
    }
  })

  try {
    await connection.start()
    console.log("大會看板：SignalR 連線成功！")
  } catch (err) {
    console.error("大會看板：SignalR 連線失敗: ", err)
  }
})
</script>

<template>
  <div class="board-container">
    <!-- 頂部大會標題 -->
    <header class="header">
      <h1>🏆 現場即時比分大看板 (Live View)</h1>
      <div class="match-info">
        <span class="badge">第 {{ currentSet }} 局進行中</span>
      </div>
    </header>

    <!-- 比分主畫面 -->
    <div class="scoreboard">
      <!-- A 隊 / 選手 -->
      <div class="team-card" :class="{ 'serving': server === 'A' }">
        <div v-if="server === 'A'" class="server-tag">🏸 發球中</div>
        <h2 class="team-name">{{ teamAName }}</h2>
        <div class="sets-won">已勝局數: {{ setA }}</div>
        <div class="score-box">{{ scoreA }}</div>
      </div>

      <div class="vs-divider">VS</div>

      <!-- B 隊 / 選手 -->
      <div class="team-card" :class="{ 'serving': server === 'B' }">
        <div v-if="server === 'B'" class="server-tag">🏸 發球中</div>
        <h2 class="team-name">{{ teamBName }}</h2>
        <div class="sets-won">已勝局數: {{ setB }}</div>
        <div class="score-box">{{ scoreB }}</div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.board-container {
  max-width: 900px;
  margin: 40px auto;
  padding: 40px;
  background-color: #0f172a;
  color: white;
  border-radius: 20px;
  box-shadow: 0 10px 30px rgba(0, 0, 0, 0.3);
  font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;
  text-align: center;
}

.header h1 {
  color: #f8fafc;
  margin-bottom: 15px;
  font-size: 28px;
}

.badge {
  background-color: #3b82f6;
  color: white;
  padding: 8px 20px;
  border-radius: 20px;
  font-weight: bold;
  font-size: 16px;
}

.scoreboard {
  display: flex;
  justify-content: center;
  align-items: center;
  gap: 30px;
  margin-top: 40px;
}

.team-card {
  flex: 1;
  background: #1e293b;
  padding: 30px;
  border-radius: 16px;
  border: 3px solid transparent;
  position: relative;
  transition: all 0.3s ease;
}

.team-card.serving {
  border-color: #10b981;
  background-color: #064e3b;
}

.server-tag {
  position: absolute;
  top: 15px;
  right: 20px;
  background-color: #10b981;
  color: white;
  padding: 4px 12px;
  border-radius: 6px;
  font-size: 14px;
  font-weight: bold;
}

.team-name {
  font-size: 24px;
  margin-bottom: 10px;
  color: #e2e8f0;
}

.sets-won {
  color: #94a3b8;
  font-size: 16px;
  margin-bottom: 20px;
}

.score-box {
  font-size: 110px;
  font-weight: bold;
  color: #facc15;
  margin: 10px 0;
}

.vs-divider {
  font-size: 36px;
  font-weight: bold;
  color: #64748b;
}
</style>