package org.dminabox;

import org.springframework.boot.SpringApplication;
import org.springframework.boot.autoconfigure.SpringBootApplication;
import org.springframework.scheduling.annotation.EnableScheduling;

/**
 * Starts the standalone solo-campaign forum.
 */
@SpringBootApplication
@EnableScheduling
public class DmInABoxApplication {

    /**
     * Creates the application entry point.
     */
    public DmInABoxApplication() {
    }

    /**
     * Starts Spring Boot and its configured campaign services.
     *
     * @param args command-line arguments
     */
    public static void main(String[] args) {
        SpringApplication.run(DmInABoxApplication.class, args);
    }
}
