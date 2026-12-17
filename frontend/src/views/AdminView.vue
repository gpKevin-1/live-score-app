<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useRoute } from 'vue-router'
import * as signalR from '@microsoft/signalr'

const route = useRoute()
const hubUrl = import.meta.env.VITE_HUB_URL || "http://localhost:5190/scoreHub"
const STORAGE_COURT_COUNT_KEY = 'manager_court_count_v1'

const chineseNumbers = ['一', '二', '三', '四', '五', '六', '七', '八']

const resolveCourtCount = () => {
      const queryCount = Number(route.query.courts)
      if (queryCount >= 1 && queryCount <= 8) {
        localStorage.setItem(STORAGE_COURT_COUNT_KEY, String(queryCount))
        return queryCount
      }
      const savedCount = Number(localStorage.getItem(STORAGE_COURT_COUNT_KEY))
      if (savedCount >= 1 && savedCount <= 8) {
        return savedCount
      }
      return 3
}

const totalCourts = ref(resolveCourtCount())

const courtOptions = computed(() => {
      return Array.from({ length: totalCourts.value }, (_, idx) => {
        const num = idx + 1
        return {
          value: `court_${num}`,
          label: `第${chineseNumbers[idx] || num}場地 (Court ${num})`
        }
      })
})

const currentCourtId = ref('court_1')
const currentMatchId = ref('match_01')
const refereeName = ref('')
const isSwapped = ref(false)

const teamAName = ref('載入中...')
const teamBName = ref('載入中...')
const scoreA = ref(0)
const scoreB = ref(0)
const setA = ref(0)
const setB = ref(0)
const currentSet = ref(1)
const server = ref('A')

const matchStatus = ref('準備中')
const elapsedSeconds = ref(0)
const isReadyForReferee = ref(false)
const readyNotice = ref('')
let timerInterval = null
let connection = null

// 依 isSwapped 決定畫面左側與右側各自對應哪一隊 ('A' 或 'B')
const leftSide = computed(() => (isSwapped.value ? 'B' : 'A'))
const rightSide = computed(() => (isSwapped.value ? 'A' : 'B'))

const getTeamInfo = (side) => {
      if (side === 'A') {
        return {
          code: 'A',
          name: teamAName.value,
          score: scoreA.value,
          isServing: server.value === 'A'
        }
      }
      return {
        code: 'B',
        name: teamBName.value,
        score: scoreB.value,
        isServing: server.value === 'B'
      }
}

const leftTeam = computed(() => getTeamInfo(leftSide.value))
const rightTeam = computed(() => getTeamInfo(rightSide.value))

// 21 分制 11 分換邊提醒（任一方達 11 分且尚未換邊時提示）
const shouldRemindSwitchSides = computed(() => {
      return matchStatus.value === '進行中' && !isSwapped.value && (scoreA.value >= 11 || scoreB.value >= 11)
})

const isValidTeamName = (name) => {
      return Boolean(
        name &&
        name !== '載入中...' &&
        name !== '未設定隊伍 A' &&
        name !== '未設定隊伍 B' &&
        name !== '尚未設定隊伍 A' &&
        name !== '尚未設定隊伍 B'
      )
}

const syncReadyNotice = () => {
      if (
        isReadyForReferee.value &&
        matchStatus.value === '準備中' &&
        isValidTeamName(teamAName.value) &&
        isValidTeamName(teamBName.value)
      ) {
        readyNotice.value = `📢 大會已備妥選手：${teamAName.value} VS ${teamBName.value}，請點擊「▶ 開始比賽」`
      } else {
        readyNotice.value = ''
      }
}

const applyStateToView = (state) => {
      if (!state) return

      currentMatchId.value = state.matchId || '未指定賽事'
      scoreA.value = state.teamAScore ?? 0
      scoreB.value = state.teamBScore ?? 0
      setA.value = state.setA ?? 0
      setB.value = state.setB ?? 0
      currentSet.value = state.currentSet ?? 1
      server.value = state.server ?? 'A'
      teamAName.value = state.teamAName || '未設定隊伍 A'
      teamBName.value = state.teamBName || '未設定隊伍 B'
      matchStatus.value = state.status || '準備中'
      elapsedSeconds.value = state.elapsedSeconds ?? 0
      isReadyForReferee.value = Boolean(state.isReadyForReferee)

      // 優先讀取 Manager 指派的 assignedAdmin，若無則讀 refereeName
      const incomingReferee =
        typeof state.assignedAdmin === 'string' && state.assignedAdmin.trim() && state.assignedAdmin.trim() !== '尚未指派'
          ? state.assignedAdmin.trim()
          : typeof state.refereeName === 'string'
            ? state.refereeName.trim()
            : ''
      refereeName.value = incomingReferee

      if (typeof state.isSwapped === 'boolean') {
        isSwapped.value = state.isSwapped
      }

      syncReadyNotice()

      if (matchStatus.value === '進行中') {
        startTimerInterval()
      } else {
        stopTimerInterval()
      }
}

const fetchCourtState = async (courtId) => {
      try {
        const state = await connection.invoke("GetCourtInfo", courtId)
        applyStateToView(state)
      } catch (err) {
        console.error("取得場地資訊失敗: ", err)
      }
}

const startTimerInterval = () => {
      stopTimerInterval()
      timerInterval = setInterval(() => {
        if (matchStatus.value === '進行中') {
          elapsedSeconds.value++
        }
      }, 1000)
}

const stopTimerInterval = () => {
      if (timerInterval) {
        clearInterval(timerInterval)
        timerInterval = null
      }
}

const formatTime = (totalSeconds) => {
      const mins = Math.floor(totalSeconds / 60)
      const secs = totalSeconds % 60
      return `${mins.toString().padStart(2, '0')}:${secs.toString().padStart(2, '0')}`
}

const handleStorageSync = async (e) => {
      if (e.key === STORAGE_COURT_COUNT_KEY && !route.query.courts) {
        totalCourts.value = resolveCourtCount()
        const isStillValid = courtOptions.value.some(opt => opt.value === currentCourtId.value)
        if (!isStillValid) {
          await changeCourt('court_1')
        }
      }
}

onMounted(async () => {
      totalCourts.value = resolveCourtCount()

      if (route.query.court) {
        const requestedCourt = String(route.query.court)
        const isValidCourt = courtOptions.value.some(opt => opt.value === requestedCourt)
        currentCourtId.value = isValidCourt ? requestedCourt : 'court_1'
      }

      window.addEventListener('storage', handleStorageSync)

      connection = new signalR.HubConnectionBuilder()
        .withUrl(hubUrl)
        .withAutomaticReconnect()
        .build()

      connection.on("ReceiveScoreUpdate", (state) => {
        if (state.courtId === currentCourtId.value) {
          applyStateToView(state)
        }
      })

      try {
        await connection.start()
        await connection.invoke("JoinCourt", currentCourtId.value)
        await fetchCourtState(currentCourtId.value)
      } catch (err) {
        console.error("裁判端連線失敗: ", err)
      }
})

onUnmounted(() => {
      stopTimerInterval()
      window.removeEventListener('storage', handleStorageSync)
})

const changeCourt = async (newCourtId) => {
      if (connection && connection.state === signalR.HubConnectionState.Connected) {
        try {
          stopTimerInterval()
          await connection.invoke("LeaveCourt", currentCourtId.value)
          currentCourtId.value = newCourtId
          teamAName.value = '載入中...'
          teamBName.value = '載入中...'
          scoreA.value = 0
          scoreB.value = 0
          isSwapped.value = false
          refereeName.value = ''
          matchStatus.value = '準備中'
          elapsedSeconds.value = 0
          isReadyForReferee.value = false
          readyNotice.value = ''

          await connection.invoke("JoinCourt", currentCourtId.value)
          await fetchCourtState(currentCourtId.value)
        } catch (err) {
          console.error("切換場地失敗: ", err)
        }
      }
}

const broadcastScore = async () => {
      if (connection && connection.state === signalR.HubConnectionState.Connected) {
        await connection.invoke("UpdateScore", {
          courtId: currentCourtId.value,
          matchId: currentMatchId.value,
          refereeName: refereeName.value.trim(),
          assignedAdmin: refereeName.value.trim() || '尚未指派',
          isSwapped: Boolean(isSwapped.value),
          teamAScore: scoreA.value,
          teamBScore: scoreB.value,
          setA: setA.value,
          setB: setB.value,
          currentSet: currentSet.value,
          server: server.value,
          teamAName: teamAName.value,
          teamBName: teamBName.value,
          status: matchStatus.value,
          elapsedSeconds: elapsedSeconds.value,
          isReadyForReferee: Boolean(isReadyForReferee.value)
        })
      }
}

const toggleSwitchSides = async () => {
      isSwapped.value = !isSwapped.value
      await broadcastScore()
}

const startMatch = async () => {
      matchStatus.value = '進行中'
      isReadyForReferee.value = false
      readyNotice.value = ''
      startTimerInterval()
      await broadcastScore()
}

const pauseMatch = async () => {
      matchStatus.value = '中場暫停'
      stopTimerInterval()
      await broadcastScore()
}

const resumeMatch = async () => {
      matchStatus.value = '進行中'
      startTimerInterval()
      await broadcastScore()
}

const endMatch = async () => {
      if (!confirm("確定要結束本場比賽嗎？結束後將鎖定計分並同步至大會紀錄區。")) return
      matchStatus.value = '已結束'
      isReadyForReferee.value = false
      readyNotice.value = ''
      stopTimerInterval()
      await broadcastScore()
}

const addScore = async (team) => {
      if (matchStatus.value !== '進行中') {
        alert(`目前狀態為「${matchStatus.value}」，請先點擊「開始比賽」或「繼續比賽」才能計分！`)
        return
      }
      if (team === 'A') { scoreA.value++; server.value = 'A' }
      else { scoreB.value++; server.value = 'B' }
      await broadcastScore()
}

const minusScore = async (team) => {
      if (matchStatus.value !== '進行中') {
        alert(`目前狀態為「${matchStatus.value}」，無法修改分數！`)
        return
      }
      if (team === 'A' && scoreA.value > 0) scoreA.value--
      if (team === 'B' && scoreB.value > 0) scoreB.value--
      await broadcastScore()
}

const resetScore = async () => {
      if (!confirm("確定要重置當前局的分數與時間嗎？")) return
      scoreA.value = 0
      scoreB.value = 0
      isSwapped.value = false
      elapsedSeconds.value = 0
      matchStatus.value = '準備中'
      isReadyForReferee.value = false
      readyNotice.value = ''
      stopTimerInterval()
      await broadcastScore()
}
</script>

<template>
    <div class="badminton-container">
        <header class="header">
            <h1>🏸 裁判計分控制台</h1>
            <div class="match-selector">
                <label>選擇執法場地：</label>
                <select v-model="currentCourtId" @change="changeCourt(currentCourtId)" class="select-box">
                    <option v-for="opt in courtOptions" :key="opt.value" :value="opt.value">
                        {{ opt.label }}
                    </option>
                </select>
                <span class="match-id-pill">賽事編號：{{ currentMatchId }}</span>
                <span class="referee-chip">👨‍⚖️ 裁判：{{ refereeName || '尚未指派' }}</span>
            </div>

            <div v-if="readyNotice" class="ready-banner">
                {{ readyNotice }}
            </div>

            <div v-if="shouldRemindSwitchSides" class="switch-hint-banner">
                💡 已達 11 分（21 分制換邊點），如需交換左右場地請按「⇄ 換邊」
            </div>

            <div class="match-control-bar">
                <div class="status-info">
                    <span class="status-badge" :class="matchStatus">狀態：{{ matchStatus }}</span>
                    <span class="timer-display">⏱️ {{ formatTime(elapsedSeconds) }}</span>
                </div>

                <div class="control-btns">
                    <button @click="startMatch" class="btn-ctrl btn-start" :disabled="matchStatus !== '準備中'">▶ 開始比賽</button>
                    <button @click="pauseMatch" class="btn-ctrl btn-pause" :disabled="matchStatus !== '進行中'">⏸ 中場暫停</button>
                    <button @click="resumeMatch" class="btn-ctrl btn-resume" :disabled="matchStatus !== '中場暫停'">⏯ 繼續比賽</button>
                    <button @click="endMatch" class="btn-ctrl btn-end" :disabled="matchStatus === '準備中' || matchStatus === '已結束'">⏹ 結束比賽</button>
                    <button @click="toggleSwitchSides" class="btn-ctrl btn-swap">
                        ⇄ 換邊 {{ isSwapped ? '（已交換）' : '' }}
                    </button>
                </div>
            </div>
        </header>

        <div class="scoreboard">
            <!-- 左側選手 -->
            <div class="team-card" :class="{ 'serving': leftTeam.isServing }">
                <div v-if="leftTeam.isServing" class="server-tag">🏸 發球</div>
                <div class="side-label">左側（{{ leftTeam.code }} 區）</div>
                <h2 class="team-name">{{ leftTeam.name }}</h2>
                <div class="score-box">{{ leftTeam.score }}</div>
                <div class="btn-group">
                    <button @click="addScore(leftTeam.code)" class="btn-add" :disabled="matchStatus !== '進行中'">+ 分</button>
                    <button @click="minusScore(leftTeam.code)" class="btn-minus" :disabled="matchStatus !== '進行中'">- 分</button>
                </div>
            </div>

            <div class="vs-divider">VS</div>

            <!-- 右側選手 -->
            <div class="team-card" :class="{ 'serving': rightTeam.isServing }">
                <div v-if="rightTeam.isServing" class="server-tag">🏸 發球</div>
                <div class="side-label">右側（{{ rightTeam.code }} 區）</div>
                <h2 class="team-name">{{ rightTeam.name }}</h2>
                <div class="score-box">{{ rightTeam.score }}</div>
                <div class="btn-group">
                    <button @click="addScore(rightTeam.code)" class="btn-add" :disabled="matchStatus !== '進行中'">+ 分</button>
                    <button @click="minusScore(rightTeam.code)" class="btn-minus" :disabled="matchStatus !== '進行中'">- 分</button>
                </div>
            </div>
        </div>

        <button @click="resetScore" class="btn-reset">重置當前局分數與狀態</button>
    </div>
</template>

<style scoped>
    .badminton-container {
        max-width: 880px;
        margin: 30px auto;
        padding: 25px;
        background: #f8fafc;
        border-radius: 16px;
        text-align: center;
        font-family: sans-serif;
    }

    .match-selector {
        margin: 15px 0;
        font-weight: bold;
        display: flex;
        justify-content: center;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
    }

    .select-box {
        padding: 6px 12px;
        font-size: 16px;
        border-radius: 6px;
    }

    .match-id-pill {
        background: #e2e8f0;
        color: #334155;
        padding: 4px 10px;
        border-radius: 6px;
        font-size: 13px;
    }

    .referee-chip {
        background: #e0e7ff;
        color: #3730a3;
        padding: 4px 12px;
        border-radius: 6px;
        font-size: 13px;
        font-weight: bold;
    }

    .ready-banner {
        background: #e0f2fe;
        color: #0369a1;
        border: 1px solid #7dd3fc;
        padding: 10px 16px;
        border-radius: 10px;
        font-weight: bold;
        font-size: 14px;
        margin: 10px auto;
        max-width: 720px;
    }

    .switch-hint-banner {
        background: #fef9c3;
        color: #854d0e;
        border: 1px solid #fde047;
        padding: 8px 16px;
        border-radius: 10px;
        font-weight: bold;
        font-size: 14px;
        margin: 10px auto;
        max-width: 720px;
    }

    .match-control-bar {
        display: flex;
        flex-direction: column;
        align-items: center;
        gap: 12px;
        margin: 15px 0;
        background: white;
        padding: 14px;
        border-radius: 12px;
        box-shadow: 0 2px 6px rgba(0, 0, 0, 0.05);
    }

    .status-info {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        justify-content: center;
        gap: 12px;
    }

    .status-badge {
        padding: 5px 12px;
        border-radius: 6px;
        font-size: 14px;
        font-weight: bold;
        background: #cbd5e1;
        color: #334155;
    }

        .status-badge.進行中 {
            background: #dcfce7;
            color: #16a34a;
        }

        .status-badge.中場暫停 {
            background: #fef3c7;
            color: #d97706;
        }

        .status-badge.已結束 {
            background: #fee2e2;
            color: #dc2626;
        }

    .timer-display {
        font-size: 20px;
        font-weight: bold;
        font-family: monospace;
        color: #1e293b;
        background: #f1f5f9;
        padding: 4px 10px;
        border-radius: 6px;
    }

    .control-btns {
        display: flex;
        flex-wrap: wrap;
        justify-content: center;
        gap: 10px;
    }

    .btn-ctrl {
        color: white;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: bold;
        font-size: 14px;
        transition: opacity 0.2s, transform 0.1s;
    }

        .btn-ctrl:active:not(:disabled) {
            transform: scale(0.97);
        }

        .btn-ctrl:disabled {
            background: #cbd5e1 !important;
            color: #64748b;
            cursor: not-allowed;
            opacity: 0.7;
        }

    .btn-start {
        background: #10b981;
    }

    .btn-pause {
        background: #f59e0b;
    }

    .btn-resume {
        background: #3b82f6;
    }

    .btn-end {
        background: #ef4444;
    }

    .btn-swap {
        background: #6366f1;
    }

    .scoreboard {
        display: flex;
        justify-content: center;
        align-items: center;
        gap: 20px;
        margin: 20px 0;
    }

    .team-card {
        flex: 1;
        background: white;
        padding: 20px;
        border-radius: 12px;
        border: 2px solid transparent;
        position: relative;
        box-shadow: 0 2px 6px rgba(0, 0, 0, 0.04);
    }

        .team-card.serving {
            border-color: #10b981;
            background: #f0fdf4;
        }

    .server-tag {
        position: absolute;
        top: 10px;
        right: 15px;
        background: #10b981;
        color: white;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 12px;
    }

    .side-label {
        font-size: 12px;
        color: #64748b;
        font-weight: bold;
    }

    .team-name {
        font-size: 20px;
        font-weight: bold;
        color: #1e293b;
        margin: 8px 0 10px;
        min-height: 30px;
    }

    .score-box {
        font-size: 70px;
        font-weight: bold;
        margin: 10px 0;
        color: #0f172a;
    }

    .btn-group {
        display: flex;
        justify-content: center;
        gap: 10px;
    }

    .btn-add {
        background: #22c55e;
        color: white;
        border: none;
        padding: 8px 20px;
        font-size: 16px;
        border-radius: 6px;
        cursor: pointer;
        font-weight: bold;
    }

    .btn-minus {
        background: #ef4444;
        color: white;
        border: none;
        padding: 8px 12px;
        font-size: 16px;
        border-radius: 6px;
        cursor: pointer;
        font-weight: bold;
    }

        .btn-add:disabled, .btn-minus:disabled {
            background: #cbd5e1;
            cursor: not-allowed;
        }

    .btn-reset {
        background: #64748b;
        color: white;
        border: none;
        padding: 8px 16px;
        border-radius: 6px;
        cursor: pointer;
        font-size: 13px;
    }
</style>