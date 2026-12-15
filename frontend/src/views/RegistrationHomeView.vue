<template>
    <div class="reg-home-container">
        <div class="reg-home-card">
            <h1>羽球比賽報名系統</h1>
            <p class="subtitle">請選擇報名方式</p>

            <div class="action-buttons">
                <button type="button" class="btn-primary" @click="openSingleForm">
                    單組報名
                </button>
                <button type="button" class="btn-secondary" @click="handleBatchClick">
                    批次報名
                </button>
            </div>

            <p v-if="batchNotice" class="notice-text">{{ batchNotice }}</p>
        </div>

        <SingleRegistrationView v-if="showSingleForm"
                                :api-base-url="apiBaseUrl"
                                @close="showSingleForm = false" />
    </div>
</template>

<script setup>
import { ref } from 'vue'
import SingleRegistrationView from './SingleRegistrationView.vue'

const apiBaseUrl = import.meta.env.VITE_API_BASE_URL || 'http://localhost:5190'
const showSingleForm = ref(false)
const batchNotice = ref('')

const openSingleForm = () => {
  batchNotice.value = ''
  showSingleForm.value = true
}

// 批次報名目前僅保留按鈕，不實作功能
const handleBatchClick = () => {
  batchNotice.value = '批次報名功能尚未開放，目前僅提供單組報名。'
}
</script>

<style scoped>
    .reg-home-container {
        min-height: 70vh;
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 24px;
        background: #f4f6fb;
    }

    .reg-home-card {
        width: 100%;
        max-width: 480px;
        background: #ffffff;
        border-radius: 14px;
        padding: 36px 28px;
        box-shadow: 0 8px 24px rgba(15, 23, 42, 0.08);
        text-align: center;
    }

        .reg-home-card h1 {
            margin: 0 0 8px;
            font-size: 24px;
            color: #1e293b;
        }

    .subtitle {
        margin: 0 0 28px;
        color: #64748b;
        font-size: 15px;
    }

    .action-buttons {
        display: flex;
        gap: 16px;
        justify-content: center;
    }

    .btn-primary,
    .btn-secondary {
        flex: 1;
        padding: 14px 18px;
        font-size: 16px;
        font-weight: 600;
        border-radius: 10px;
        cursor: pointer;
        border: none;
        transition: transform 0.12s ease, opacity 0.15s ease;
    }

    .btn-primary {
        background: #2563eb;
        color: #ffffff;
    }

        .btn-primary:hover {
            background: #1d4ed8;
        }

    .btn-secondary {
        background: #e2e8f0;
        color: #334155;
    }

        .btn-secondary:hover {
            background: #cbd5e1;
        }

    .notice-text {
        margin-top: 18px;
        font-size: 14px;
        color: #475569;
    }
</style>