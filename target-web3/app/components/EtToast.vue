<script setup lang="ts">
const { message } = useToast();
</script>

<template>
    <Teleport to="body">
        <div
            v-if="message"
            class="fixed bottom-20 left-1/2 -translate-x-1/2 z-50 px-4 py-2.5 rounded-full bg-gray-900/90 text-white text-sm shadow-lg whitespace-nowrap"
        >
            {{ message }}
        </div>
    </Teleport>
</template>
